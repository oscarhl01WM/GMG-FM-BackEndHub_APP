using System.Text.Json;
using Hub.Business.ActivityResults;
using Hub.Business.ActivityTracking;
using Hub.Business.Authorization;
using Hub.Business.RouteAssignments;
using Hub.Models.Enums;
using Hub.Repositories.ActivityTracking;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Hub.UnitTests.ActivityTracking;

public sealed class ActivityTrackingBulkRealSendTests
{
    private static JsonElement J<T>(T value) => JsonSerializer.SerializeToElement(value);
    private static ActivityResultDetail Detail(Guid id, decimal grade = 60) => new(
        id, Guid.NewGuid(), Guid.NewGuid(), "Curso", new("minimumGrade", 70),
        new(1, [], [], []), new(J(grade), [], []), new("failed", [], false),
        "none", true, false, null, []);
    private static AuthorizationDecision Allowed => new(true, AuthorizationBasis.OwnPortfolio, AuthorizationReasonCode.Allowed);

    [Fact]
    public async Task PreviewChecksSendCapabilityForTheProposedValue()
    {
        var id = Guid.NewGuid(); var query = new Query(Detail(id));
        await using var provider = new ServiceCollection().AddSingleton<IActivityResultQuery>(query).BuildServiceProvider();
        var result = await new ActivityTrackingBulkService(provider.GetRequiredService<IServiceScopeFactory>())
            .PreviewAsync(Guid.NewGuid(), new([new(id)], "minimumGrade", J(80)), default);
        Assert.True(Assert.Single(result).CanRequestSend);
        Assert.Equal(80, query.Proposal!.Values.CriterionValue!.Value.GetDecimal());
    }

    [Fact]
    public async Task CompleteRowRemainsLocalOnlyWhenSendCannotBeVerified()
    {
        var id = Guid.NewGuid(); var query = new Query(Detail(id)) { CanSend = false };
        await using var provider = new ServiceCollection().AddSingleton<IActivityResultQuery>(query).BuildServiceProvider();
        var result = Assert.Single(await new ActivityTrackingBulkService(provider.GetRequiredService<IServiceScopeFactory>())
            .PreviewAsync(Guid.NewGuid(), new([new(id)], "minimumGrade", J(80)), default));
        Assert.Equal("complete", result.Classification);
        Assert.False(result.CanRequestSend);
        Assert.Equal("unavailable", result.SendStatus);
    }

    [Fact]
    public async Task PreviewDistinguishesVerifiedEquivalentContentFromOtherUnavailableSends()
    {
        var id = Guid.NewGuid();
        var detail = Detail(id) with { HasConfirmedSync = true, SyncStatus = "confirmed" };
        var verified = new Query(detail) { CanSend = false, ContentAlreadySynced = true };
        await using var provider = new ServiceCollection().AddSingleton<IActivityResultQuery>(verified).BuildServiceProvider();
        var result = Assert.Single(await new ActivityTrackingBulkService(provider.GetRequiredService<IServiceScopeFactory>())
            .PreviewAsync(Guid.NewGuid(), new([new(id)], "minimumGrade", J(80)), default));
        Assert.Equal("already_synced", result.SendStatus);
        Assert.False(result.CanRequestSend);

        var notEquivalent = new Query(detail) { CanSend = false };
        await using var other = new ServiceCollection().AddSingleton<IActivityResultQuery>(notEquivalent).BuildServiceProvider();
        result = Assert.Single(await new ActivityTrackingBulkService(other.GetRequiredService<IServiceScopeFactory>())
            .PreviewAsync(Guid.NewGuid(), new([new(id)], "minimumGrade", J(80)), default));
        Assert.Equal("unavailable", result.SendStatus);
    }

    [Fact]
    public async Task MarkedRowAcceptsOneRealSendWithoutASeparateLocalWrite()
    {
        var id = Guid.NewGuid(); var operation = Guid.NewGuid(); var mutation = new Mutation(); var sender = new Sender();
        await using var provider = Provider(new Query(Detail(id)), mutation, sender);
        var result = await new ActivityTrackingBulkService(provider.GetRequiredService<IServiceScopeFactory>())
            .SaveAsync(Guid.NewGuid(), new([new(id, "none", RequestSend: true, OperationId: operation)], "minimumGrade", J(80)), default);
        var row = Assert.Single(result);
        Assert.Equal("saved", row.Status);
        Assert.Equal("queued", row.SendStatus);
        Assert.Equal(operation, row.OperationId);
        Assert.Equal("saveAndSend", sender.Proposal!.Mode);
        Assert.Equal(0, mutation.Calls);
    }

    [Fact]
    public async Task KnownRejectedSendFallsBackToAuthorizedLocalSave()
    {
        var id = Guid.NewGuid(); var mutation = new Mutation(); var sender = new Sender { Failure = new ActivityResultWriteException("mapping_changed") };
        await using var provider = Provider(new Query(Detail(id)), mutation, sender);
        var result = await new ActivityTrackingBulkService(provider.GetRequiredService<IServiceScopeFactory>())
            .SaveAsync(Guid.NewGuid(), new([new(id, "none", RequestSend: true, OperationId: Guid.NewGuid())], "minimumGrade", J(80)), default);
        var row = Assert.Single(result);
        Assert.Equal("saved", row.Status);
        Assert.Equal("rejected", row.SendStatus);
        Assert.Equal("mapping_changed", row.SendFailureCode);
        Assert.Equal(1, mutation.Calls);
    }

    [Fact]
    public async Task UnknownAcceptanceDoesNotRetryOrFallBack()
    {
        var id = Guid.NewGuid(); var mutation = new Mutation(); var sender = new Sender { Failure = new InvalidOperationException("fallo sintético") };
        await using var provider = Provider(new Query(Detail(id)), mutation, sender);
        var result = await new ActivityTrackingBulkService(provider.GetRequiredService<IServiceScopeFactory>())
            .SaveAsync(Guid.NewGuid(), new([new(id, "none", RequestSend: true, OperationId: Guid.NewGuid())], "minimumGrade", J(80)), default);
        Assert.Equal("indeterminate", Assert.Single(result).Status);
        Assert.Equal(0, mutation.Calls);
        Assert.Equal(1, sender.Calls);
    }

    [Fact]
    public async Task VersionConflictDoesNotFallBackOrOverwriteTheNewerResult()
    {
        var id = Guid.NewGuid(); var mutation = new Mutation(); var sender = new Sender { Failure = new ActivityResultWriteException("result_version_conflict") };
        await using var provider = Provider(new Query(Detail(id)), mutation, sender);
        var result = await new ActivityTrackingBulkService(provider.GetRequiredService<IServiceScopeFactory>())
            .SaveAsync(Guid.NewGuid(), new([new(id, "none", RequestSend: true, OperationId: Guid.NewGuid())], "minimumGrade", J(80)), default);
        Assert.Equal("result_version_conflict", Assert.Single(result).Status);
        Assert.Equal(0, mutation.Calls);
    }

    [Fact]
    public async Task UnchangedCriterionUsesSavedModeWithoutAnotherRevision()
    {
        var id = Guid.NewGuid(); var mutation = new Mutation(); var sender = new Sender();
        await using var provider = Provider(new Query(Detail(id, 80) with { Version = Guid.NewGuid().ToString("D") }), mutation, sender);
        var version = ((Query)provider.GetRequiredService<IActivityResultQuery>()).Detail.Version;
        var result = await new ActivityTrackingBulkService(provider.GetRequiredService<IServiceScopeFactory>())
            .SaveAsync(Guid.NewGuid(), new([new(id, version, RequestSend: true, OperationId: Guid.NewGuid())], "minimumGrade", J(80)), default);
        Assert.Equal("unchanged", Assert.Single(result).Status);
        Assert.Equal("saved", sender.Proposal!.Mode);
        Assert.Null(sender.Proposal.Values);
        Assert.Equal(0, mutation.Calls);
    }

    [Fact]
    public async Task IncompleteMarkedRowIsSavedLocallyWithoutCallingSend()
    {
        var id = Guid.NewGuid(); var mutation = new Mutation(); var sender = new Sender();
        await using var provider = Provider(new Query(Detail(id)), mutation, sender);
        var result = await new ActivityTrackingBulkService(provider.GetRequiredService<IServiceScopeFactory>())
            .SaveAsync(Guid.NewGuid(), new([new(id, "none", RequestSend: true, OperationId: Guid.NewGuid())], "minimumGrade", J(50)), default);
        var row = Assert.Single(result);
        Assert.Equal("saved", row.Status);
        Assert.Equal("send_not_ready", row.SendFailureCode);
        Assert.Equal(1, mutation.Calls);
        Assert.Equal(0, sender.Calls);
    }

    [Fact]
    public async Task RejectsMissingOrRepeatedSendIdentityBeforeWriting()
    {
        var first = Guid.NewGuid(); var second = Guid.NewGuid(); var operation = Guid.NewGuid();
        var mutation = new Mutation(); var sender = new Sender();
        await using var provider = Provider(new Query(Detail(first)), mutation, sender);
        var service = new ActivityTrackingBulkService(provider.GetRequiredService<IServiceScopeFactory>());
        await Assert.ThrowsAsync<ArgumentException>(() => service.SaveAsync(Guid.NewGuid(),
            new([new(first, "none", RequestSend: true)], "minimumGrade", J(80)), default));
        await Assert.ThrowsAsync<ArgumentException>(() => service.SaveAsync(Guid.NewGuid(),
            new([new(first, "none", RequestSend: true, OperationId: operation), new(second, "none", RequestSend: true, OperationId: operation)], "minimumGrade", J(80)), default));
        Assert.Equal(0, mutation.Calls);
        Assert.Equal(0, sender.Calls);
    }

    private static ServiceProvider Provider(Query query, Mutation mutation, Sender sender) => new ServiceCollection()
        .AddSingleton<IActivityResultQuery>(query).AddSingleton<IBulkActivityResultMutationAuthorizer>(mutation)
        .AddSingleton<IActivitySendRequestService>(sender).BuildServiceProvider();

    private sealed class Query(ActivityResultDetail detail) : IActivityResultQuery
    {
        public ActivityResultDetail Detail { get; } = detail;
        public ActivityResultProposal? Proposal { get; private set; }
        public bool CanSend { get; init; } = true;
        public bool ContentAlreadySynced { get; init; }
        public Task<ActivityResultQueryResult> FindAsync(Guid actorId, Guid assignmentId, CancellationToken token) => Task.FromResult(new ActivityResultQueryResult("ok", Detail));
        public Task<ActivityResultQueryResult> EvaluateAsync(Guid actorId, Guid assignmentId, ActivityResultProposal proposal, CancellationToken token)
        {
            Proposal = proposal;
            return Task.FromResult(new ActivityResultQueryResult("ok", Evaluation: new("passed", [], true) { CanRequestSend = CanSend },
                ContentAlreadySynced: ContentAlreadySynced));
        }
    }
    private sealed class Mutation : IBulkActivityResultMutationAuthorizer
    {
        public int Calls { get; private set; }
        public Task<RouteMutationAuthorizationResult<ActivityResultSaved>> SaveAsync(Guid actorId, Guid assignmentId, string version,
            ActivityResultValues values, bool correctionConfirmed, CancellationToken token)
        {
            Calls++;
            return Task.FromResult(new RouteMutationAuthorizationResult<ActivityResultSaved>(Allowed,
                new(Guid.NewGuid(), Guid.NewGuid().ToString("D"), new("passed", [], true), values)));
        }
    }
    private sealed class Sender : IActivitySendRequestService
    {
        public ActivitySendProposal? Proposal { get; private set; }
        public Exception? Failure { get; init; }
        public int Calls { get; private set; }
        public Task<RouteMutationAuthorizationResult<ActivitySendAccepted>> AcceptAsync(Guid actorId, Guid assignmentId, ActivitySendProposal? proposal, CancellationToken token)
        {
            Calls++; Proposal = proposal;
            if (Failure is not null) throw Failure;
            return Task.FromResult(new RouteMutationAuthorizationResult<ActivitySendAccepted>(Allowed, new(proposal!.OperationId, "queued", Guid.NewGuid().ToString("D"))));
        }
    }
}
