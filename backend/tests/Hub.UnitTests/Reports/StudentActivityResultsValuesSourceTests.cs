using System.Text.Json;
using Hub.Business.Activities;
using Hub.Business.ActivityResults;
using Hub.Repositories.Persistence;
using Hub.Repositories.Reports;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace Hub.UnitTests.Reports;

public sealed class StudentActivityResultsValuesSourceTests
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    private static string Json<T>(T value) => JsonSerializer.Serialize(value, Options);
    private static HubDbContext Database() => new(new DbContextOptionsBuilder<HubDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString())
        .ConfigureWarnings(warnings => warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options);
    private static ActivityAssignmentRow Assignment(Guid id, Guid field) => new()
    {
        Id = id, StudentId = Guid.NewGuid(), ActivityId = Guid.NewGuid(), TypeId = Guid.NewGuid(), Status = 0,
        AssignedByUserId = Guid.NewGuid(), CriterionSnapshot = Json(new[] { new ActivityCriterion("minimumGrade", 70) }),
        TemplateSnapshot = Json(new ActivityTemplateView(1, [], [], [new(field, "Comentario", "text", true)]))
    };
    [Fact]
    public async Task ReturnsOnlyAuthorizedResultAndCapturedField()
    {
        await using var db = Database();
        var allowed = Guid.NewGuid(); var other = Guid.NewGuid(); var field = Guid.NewGuid();
        db.ActivityAssignments.AddRange(Assignment(allowed, field), Assignment(other, field));
        foreach (var id in new[] { allowed, other })
            db.ActivityResults.Add(new ActivityResultRow { Id = Guid.NewGuid(), AssignmentId = id, Version = Guid.NewGuid(), CriterionState = "passed",
                Values = Json(new ActivityResultValues(JsonSerializer.SerializeToElement(85), [],
                    [new(field, JsonSerializer.SerializeToElement("Dato"))])) });
        await db.SaveChangesAsync();
        var source = new StudentActivityResultsValuesSource(db, new Guard(SyncCapabilityState.ClosedWithoutConfirmations),
            new Evidence(SyncEvidenceReadResult.AuthoritativeAbsent()));
        var result = await source.ReadAsync([allowed], default);
        Assert.Single(result);
        Assert.Equal("Dato", Assert.Single(result[allowed].Fields.Items).Value.Value);
        Assert.DoesNotContain(other, result.Keys);
    }
    [Theory]
    [InlineData(SyncCapabilityState.Unknown)]
    [InlineData(SyncCapabilityState.SendingEnabled)]
    public async Task GuardOrEvidenceUnavailableNeverExposesStoredValues(SyncCapabilityState state)
    {
        await using var db = Database();
        var id = Guid.NewGuid(); var field = Guid.NewGuid();
        db.ActivityAssignments.Add(Assignment(id, field));
        await db.SaveChangesAsync();
        var source = new StudentActivityResultsValuesSource(db, new Guard(state), new Evidence(SyncEvidenceReadResult.Unavailable()));
        Assert.Empty(await source.ReadAsync([id], default));
    }
    private sealed class Guard(SyncCapabilityState state) : ISyncCapabilityStateReader
    {
        public Task<SyncCapabilityState> ReadLockedAsync(CancellationToken token) => Task.FromResult(state);
    }
    private sealed class Evidence(SyncEvidenceReadResult result) : ISyncEvidenceReader
    {
        public Task<SyncEvidenceReadResult> ReadAsync(Guid id, CancellationToken token) => Task.FromResult(result);
    }
}
