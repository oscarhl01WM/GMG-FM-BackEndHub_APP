using System.Text.Json;
using Hub.Business.Activities;
using Hub.Business.ActivityResults;
using Hub.Business.ActivityTracking;
using Hub.Business.Authorization;
using Hub.Business.RouteAssignments;
using Hub.Models.Enums;
using Hub.Repositories.ActivityTracking;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Hub.UnitTests.ActivityTracking;

public sealed class ActivityTrackingBulkServiceTests
{
    private static JsonElement J<T>(T value) => JsonSerializer.SerializeToElement(value);
    private static ActivityResultDetail Detail(Guid id, decimal minimum, Guid field, bool canEdit = true) => new(
        id, Guid.NewGuid(), Guid.NewGuid(), "Curso", new("minimumGrade", minimum),
        new(1, [], [], [new(field, "Centro", "text", true)]),
        new(J(60), [], [new(field, J("Centro A"))]), new("failed", [], false), "none", canEdit, false, null, []);

    [Fact]
    public async Task PreviewUsesEachMinimumAndRejectsMixedCriteria()
    {
        var first = Guid.NewGuid(); var second = Guid.NewGuid(); var field = Guid.NewGuid();
        var query = new FakeQuery(new() { [first] = Detail(first, 70, field), [second] = Detail(second, 85, field) });
        await using var provider = new ServiceCollection().AddSingleton<IActivityResultQuery>(query)
            .AddSingleton<IBulkActivityResultMutationAuthorizer>(new FakeMutation()).BuildServiceProvider();
        var service = new ActivityTrackingBulkService(provider.GetRequiredService<IServiceScopeFactory>());
        var request = new BulkCriterionRequest([new(first), new(second)], "minimumGrade", J(80));
        var preview = await service.PreviewAsync(Guid.NewGuid(), request, default);
        Assert.Equal("complete", preview[0].Classification);
        Assert.Equal("failed", preview[1].Classification);
        query.Details[second] = query.Details[second] with { Criterion = new("attendance", null) };
        await Assert.ThrowsAsync<ArgumentException>(() => service.PreviewAsync(Guid.NewGuid(), request, default));
    }

    [Fact]
    public async Task SavesEligibleRowsWithoutChangingFieldsAndReportsConflictsSeparately()
    {
        var first = Guid.NewGuid(); var second = Guid.NewGuid(); var denied = Guid.NewGuid(); var field = Guid.NewGuid();
        var query = new FakeQuery(new() { [first] = Detail(first, 70, field), [second] = Detail(second, 85, field), [denied] = Detail(denied, 70, field, false) });
        var mutation = new FakeMutation();
        await using var provider = new ServiceCollection().AddSingleton<IActivityResultQuery>(query)
            .AddSingleton<IBulkActivityResultMutationAuthorizer>(mutation).BuildServiceProvider();
        var service = new ActivityTrackingBulkService(provider.GetRequiredService<IServiceScopeFactory>());
        var request = new BulkCriterionRequest([new(first, "none"), new(second, Guid.NewGuid().ToString()), new(denied, "none")], "minimumGrade", J(80));
        var result = await service.SaveAsync(Guid.NewGuid(), request, default);
        Assert.Equal("saved", result[0].Status);
        Assert.Null(result[0].SendStatus);
        Assert.Equal("conflict", result[1].Status);
        Assert.Equal("unavailable", result[2].Status);
        Assert.Single(mutation.Writes);
        Assert.Equal("Centro A", mutation.Writes[0].Fields[0].Value!.Value.GetString());
        Assert.Equal(80, mutation.Writes[0].CriterionValue!.Value.GetDecimal());
    }

    [Fact]
    public async Task RejectsDuplicateRowsAndInvalidGradesBeforeSaving()
    {
        var id = Guid.NewGuid();
        var mutation = new FakeMutation();
        await using var provider = new ServiceCollection().AddSingleton<IActivityResultQuery>(new FakeQuery(new()))
            .AddSingleton<IBulkActivityResultMutationAuthorizer>(mutation).BuildServiceProvider();
        var service = new ActivityTrackingBulkService(provider.GetRequiredService<IServiceScopeFactory>());
        await Assert.ThrowsAsync<ArgumentException>(() => service.SaveAsync(Guid.NewGuid(), new([new(id), new(id)], "minimumGrade", J(80)), default));
        await Assert.ThrowsAsync<ArgumentException>(() => service.SaveAsync(Guid.NewGuid(), new([new(id)], "minimumGrade", J(101)), default));
        Assert.Empty(mutation.Writes);
    }

    [Fact]
    public async Task OmitsRetiredRowsAndKeepsUnknownFailuresIndeterminateWithoutLosingOtherSuccesses()
    {
        var saved = Guid.NewGuid(); var retired = Guid.NewGuid(); var uncertain = Guid.NewGuid(); var field = Guid.NewGuid();
        var query = new FakeQuery(new() { [saved] = Detail(saved, 70, field), [retired] = Detail(retired, 70, field), [uncertain] = Detail(uncertain, 70, field) });
        var mutation = new FakeMutation();
        mutation.Failures[retired] = new ActivityResultWriteException("assignment_retired");
        mutation.Failures[uncertain] = new InvalidOperationException("synthetic failure");
        await using var provider = new ServiceCollection().AddSingleton<IActivityResultQuery>(query)
            .AddSingleton<IBulkActivityResultMutationAuthorizer>(mutation).BuildServiceProvider();
        var service = new ActivityTrackingBulkService(provider.GetRequiredService<IServiceScopeFactory>());
        var rows = await service.SaveAsync(Guid.NewGuid(), new([new(saved, "none"), new(retired, "none"), new(uncertain, "none")], "minimumGrade", J(80)), default);
        Assert.Equal("saved", rows[0].Status);
        Assert.Equal("assignment_retired", rows[1].Status);
        Assert.Equal("indeterminate", rows[2].Status);
        Assert.Single(mutation.Writes);
    }

    [Fact]
    public async Task PreviewIdentifiesChangesProtectedByConfirmedSync()
    {
        var id = Guid.NewGuid(); var field = Guid.NewGuid();
        var query = new FakeQuery(new() { [id] = Detail(id, 70, field) with { HasConfirmedSync = true } });
        await using var provider = new ServiceCollection().AddSingleton<IActivityResultQuery>(query)
            .AddSingleton<IBulkActivityResultMutationAuthorizer>(new FakeMutation()).BuildServiceProvider();
        var service = new ActivityTrackingBulkService(provider.GetRequiredService<IServiceScopeFactory>());
        var changed = await service.PreviewAsync(Guid.NewGuid(), new([new(id)], "minimumGrade", J(80)), default);
        var unchanged = await service.PreviewAsync(Guid.NewGuid(), new([new(id)], "minimumGrade", J(60)), default);
        Assert.True(Assert.Single(changed).RequiresCorrection);
        Assert.False(Assert.Single(unchanged).RequiresCorrection);
    }

    [Fact]
    public async Task PreviewOmitsChangesProtectedByAnInProgressSendButAllowsAnUnchangedValue()
    {
        var id = Guid.NewGuid(); var field = Guid.NewGuid();
        var query = new FakeQuery(new() { [id] = Detail(id, 70, field) with { HasTemporarySendProtection = true } });
        await using var provider = new ServiceCollection().AddSingleton<IActivityResultQuery>(query)
            .AddSingleton<IBulkActivityResultMutationAuthorizer>(new FakeMutation()).BuildServiceProvider();
        var service = new ActivityTrackingBulkService(provider.GetRequiredService<IServiceScopeFactory>());
        var changed = await service.PreviewAsync(Guid.NewGuid(), new([new(id)], "minimumGrade", J(80)), default);
        var unchanged = await service.PreviewAsync(Guid.NewGuid(), new([new(id)], "minimumGrade", J(60)), default);
        Assert.Equal("unavailable", Assert.Single(changed).Status);
        Assert.Equal("available", Assert.Single(unchanged).Status);
    }

    [Theory]
    [InlineData("attendance", true, "complete")]
    [InlineData("attendance", false, "failed")]
    [InlineData("passFail", true, "complete")]
    [InlineData("passFail", false, "failed")]
    public async Task PreviewEvaluatesExplicitBooleanCriteria(string kind, bool value, string classification)
    {
        var id = Guid.NewGuid(); var field = Guid.NewGuid();
        var detail = Detail(id, 70, field) with { Criterion = new(kind, null), Values = new(J(false), [], [new(field, J("Centro A"))]) };
        await using var provider = new ServiceCollection().AddSingleton<IActivityResultQuery>(new FakeQuery(new() { [id] = detail }))
            .AddSingleton<IBulkActivityResultMutationAuthorizer>(new FakeMutation()).BuildServiceProvider();
        var service = new ActivityTrackingBulkService(provider.GetRequiredService<IServiceScopeFactory>());
        var result = await service.PreviewAsync(Guid.NewGuid(), new([new(id)], kind, J(value)), default);
        Assert.Equal(classification, Assert.Single(result).Classification);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(100, true)]
    [InlineData(85.25, true)]
    [InlineData(-1, false)]
    [InlineData(100.01, false)]
    [InlineData(85.123, false)]
    public async Task BulkGradeHonorsTheApprovedRangeAndPrecision(decimal grade, bool valid)
    {
        var id = Guid.NewGuid(); var field = Guid.NewGuid();
        await using var provider = new ServiceCollection().AddSingleton<IActivityResultQuery>(new FakeQuery(new() { [id] = Detail(id, 70, field) }))
            .AddSingleton<IBulkActivityResultMutationAuthorizer>(new FakeMutation()).BuildServiceProvider();
        var service = new ActivityTrackingBulkService(provider.GetRequiredService<IServiceScopeFactory>());
        var request = new BulkCriterionRequest([new(id)], "minimumGrade", J(grade));
        if (valid) Assert.Equal("available", Assert.Single(await service.PreviewAsync(Guid.NewGuid(), request, default)).Status);
        else await Assert.ThrowsAsync<ArgumentException>(() => service.PreviewAsync(Guid.NewGuid(), request, default));
    }

    private sealed class FakeQuery(Dictionary<Guid, ActivityResultDetail> details) : IActivityResultQuery
    {
        public Dictionary<Guid, ActivityResultDetail> Details { get; } = details;
        public Task<ActivityResultQueryResult> FindAsync(Guid actorId, Guid assignmentId, CancellationToken token) =>
            Task.FromResult(Details.TryGetValue(assignmentId, out var value) ? new ActivityResultQueryResult("ok", value) : new("not_found"));
        public Task<ActivityResultQueryResult> EvaluateAsync(Guid actorId, Guid assignmentId, ActivityResultProposal proposal, CancellationToken token) => throw new NotSupportedException();
    }
    private sealed class FakeMutation : IBulkActivityResultMutationAuthorizer
    {
        public List<ActivityResultValues> Writes { get; } = [];
        public Dictionary<Guid, Exception> Failures { get; } = [];
        public Task<RouteMutationAuthorizationResult<ActivityResultSaved>> SaveAsync(Guid actorId, Guid assignmentId, string version,
            ActivityResultValues values, bool correctionConfirmed, CancellationToken token)
        {
            if (Failures.TryGetValue(assignmentId, out var error)) throw error;
            Writes.Add(values);
            var decision = new AuthorizationDecision(true, AuthorizationBasis.OwnPortfolio, AuthorizationReasonCode.Allowed);
            return Task.FromResult(new RouteMutationAuthorizationResult<ActivityResultSaved>(decision,
                new(Guid.NewGuid(), Guid.NewGuid().ToString(), new("passed", [], true), values)));
        }
    }
}
