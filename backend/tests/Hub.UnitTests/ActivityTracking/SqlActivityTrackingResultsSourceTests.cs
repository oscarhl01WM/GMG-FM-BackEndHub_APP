using System.Text.Json;
using Hub.Business.Activities;
using Hub.Business.ActivityResults;
using Hub.Business.ActivityTracking;
using Hub.Repositories.ActivityTracking;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace Hub.UnitTests.ActivityTracking;

public sealed class SqlActivityTrackingResultsSourceTests
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    private static string Json<T>(T value) => JsonSerializer.Serialize(value, Options);
    private static JsonElement J<T>(T value) => JsonSerializer.SerializeToElement(value);
    private static HubDbContext Database() => new(new DbContextOptionsBuilder<HubDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString())
        .ConfigureWarnings(warnings => warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options);
    private static ActivityAssignmentRow Assignment(Guid id, Guid studentId, Guid fieldId, int status = 0) => new()
    {
        Id = id, StudentId = studentId, ActivityId = Guid.NewGuid(), TypeId = Guid.NewGuid(), Status = status,
        AssignedByUserId = Guid.NewGuid(), CriterionSnapshot = Json(new[] { new ActivityCriterion("minimumGrade", 70) }),
        TemplateSnapshot = Json(new ActivityTemplateView(1, [], [], [new(fieldId, "Comentario", "text", false)]))
    };
    private static ActivityResultRow Result(Guid assignmentId, Guid fieldId, decimal grade, string comment) => new()
    {
        Id = Guid.NewGuid(), AssignmentId = assignmentId, Version = Guid.NewGuid(), CriterionState = "passed",
        Values = Json(new ActivityResultValues(J(grade), [], [new(fieldId, J(comment))]))
    };

    [Fact]
    public async Task ReadsOnlyAuthorizedAssignmentsAndKeepsHistoricalResultsSeparate()
    {
        await using var db = Database();
        var old = Guid.NewGuid(); var current = Guid.NewGuid(); var unauthorized = Guid.NewGuid();
        var student = Guid.NewGuid(); var field = Guid.NewGuid();
        db.ActivityAssignments.AddRange(Assignment(old, student, field, 1), Assignment(current, student, field), Assignment(unauthorized, Guid.NewGuid(), field));
        db.ActivityResults.AddRange(Result(old, field, 50, "Anterior"), Result(current, field, 90, "Actual"), Result(unauthorized, field, 100, "Privado"));
        await db.SaveChangesAsync();
        var source = new SqlActivityTrackingResultsSource(db, new Guard(SyncCapabilityState.ClosedWithoutConfirmations));
        var values = await source.ReadAsync([old, current], [new(old, field), new(current, field), new(unauthorized, field)], default);
        Assert.Equal(2, values.Evaluations.Count);
        Assert.Equal("failed", values.Evaluations[old].ActivityState.Value);
        Assert.Equal("90", values.Evaluations[current].Result.Display);
        Assert.Empty(values.Fields);
        Assert.DoesNotContain(unauthorized, values.Evaluations.Keys);
        Assert.DoesNotContain(new TrackingFieldKey(unauthorized, field), values.Fields.Keys);
    }

    [Theory]
    [InlineData(SyncCapabilityState.Unknown)]
    [InlineData(SyncCapabilityState.SendingEnabled)]
    [InlineData(SyncCapabilityState.ConfirmationsImported)]
    public async Task UnavailableEvidenceDoesNotExposeValuesOrAssertAbsence(SyncCapabilityState state)
    {
        await using var db = Database();
        var id = Guid.NewGuid(); var field = Guid.NewGuid();
        db.ActivityAssignments.Add(Assignment(id, Guid.NewGuid(), field));
        db.ActivityResults.Add(Result(id, field, 80, "Dato"));
        await db.SaveChangesAsync();
        var values = await new SqlActivityTrackingResultsSource(db, new Guard(state)).ReadAsync([id], [new(id, field)], default);
        Assert.Empty(values.Evaluations);
        Assert.Empty(values.Fields);
    }

    [Fact]
    public async Task MissingResultIsPendingAndInvalidStoredDataDoesNotHideOtherAssignments()
    {
        await using var db = Database();
        var missing = Guid.NewGuid(); var invalid = Guid.NewGuid(); var field = Guid.NewGuid();
        db.ActivityAssignments.AddRange(Assignment(missing, Guid.NewGuid(), field), Assignment(invalid, Guid.NewGuid(), field));
        db.ActivityResults.Add(new ActivityResultRow { Id = Guid.NewGuid(), AssignmentId = invalid, Version = Guid.NewGuid(), Values = "{}", CriterionState = "pending" });
        await db.SaveChangesAsync();
        var result = await new SqlActivityTrackingResultsSource(db, new Guard(SyncCapabilityState.ClosedWithoutConfirmations))
            .ReadAsync([missing, invalid], [new(missing, field), new(invalid, field)], default);
        Assert.Equal("pending", result.Evaluations[missing].ActivityState.Value);
        Assert.Equal("missing", result.Evaluations[missing].Result.State);
        Assert.Empty(result.Fields);
        Assert.DoesNotContain(invalid, result.Evaluations.Keys);
        Assert.DoesNotContain(new TrackingFieldKey(invalid, field), result.Fields.Keys);
    }

    [Fact]
    public async Task RequeryReflectsTheLatestSavedResult()
    {
        await using var db = Database();
        var id = Guid.NewGuid(); var field = Guid.NewGuid();
        db.ActivityAssignments.Add(Assignment(id, Guid.NewGuid(), field));
        var saved = Result(id, field, 50, "Dato");
        db.ActivityResults.Add(saved);
        await db.SaveChangesAsync();
        var source = new SqlActivityTrackingResultsSource(db, new Guard(SyncCapabilityState.ClosedWithoutConfirmations));
        Assert.Equal("failed", (await source.ReadAsync([id], [], default)).Evaluations[id].ActivityState.Value);
        saved.Values = Json(new ActivityResultValues(J(85), [], [new(field, J("Dato"))]));
        await db.SaveChangesAsync();
        var updated = (await source.ReadAsync([id], [], default)).Evaluations[id];
        Assert.Equal("approved", updated.ActivityState.Value);
        Assert.Equal("85", updated.Result.Display);
    }

    private sealed class Guard(SyncCapabilityState state) : ISyncCapabilityStateReader
    {
        public Task<SyncCapabilityState> ReadLockedAsync(CancellationToken cancellationToken) => Task.FromResult(state);
    }
}
