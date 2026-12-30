using Hub.Api.Observability;
using Hub.Business.Authorization;
using Hub.Business.ActivityResults;
using Hub.Business.Activities;
using Hub.Business.ActivityTracking;
using Hub.Business.ActivityTypes;
using Hub.Business.Identity;
using Hub.Business.RouteAssignments;
using Hub.Models.Activities;
using Hub.Models.ActivityTypes;
using Hub.Models.Enums;
using Hub.Models.Identity;
using Hub.Models.Routes;
using Hub.Models.Students;
using Hub.Repositories.Identity;
using Hub.Repositories.ActivityResults;
using Hub.Repositories.ActivityTracking;
using Hub.Repositories.Activities;
using Hub.Repositories.Persistence;
using Hub.Repositories.RouteAssignments;
using Hub.Models.RouteAssignments;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using System.Data;
using System.Data.Common;
using System.Text.Json;
using Xunit;

namespace Hub.UnitTests.RouteAssignments;

public sealed class IsolatedRetirementSqlFactAttribute : FactAttribute
{
    public IsolatedRetirementSqlFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("HUB_RUT05_TEST_CONNECTION")))
            Skip = "Requiere SQL aislado con datos sintéticos para RUT-05.";
    }
}

public sealed class ActivityRetirementSqlTests
{
    [IsolatedRetirementSqlFact]
    public async Task ValidActivityCanBeSentWithoutManualConfiguration()
    {
        var fixture = await SeedAsync("select");
        await ConfigureResultAsync(fixture);
        await using var db = CreateDb();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var availability = new ActivitySendAvailability(db, new ActivitySendPrincipalSourceResolver(db), new ClosedSendCapability());
        var values = new ActivityResultValues(JsonSerializer.SerializeToElement(85), [], []);
        Assert.True((await availability.EvaluateAsync(fixture.AssignmentId, values, default)).CanRequestSend);
        await db.ActivityAssignments.Where(x => x.Id == fixture.AssignmentId).ExecuteUpdateAsync(x => x.SetProperty(y => y.Status, 1));
        Assert.False((await availability.EvaluateAsync(fixture.AssignmentId, values, default)).CanRequestSend);
        await transaction.RollbackAsync();
    }

    [IsolatedRetirementSqlFact]
    public async Task EvidenceCanBeReadWithoutManualHistoryFlag()
    {
        var fixture = await SeedAsync();
        await using var db = CreateDb();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var evidence = await new SyncEvidenceReader(db, new ClosedSendCapability()).ReadAsync(fixture.AssignmentId, default);
        Assert.Equal(SyncEvidenceStatus.AuthoritativeAbsent, evidence.Status);
        await transaction.RollbackAsync();
    }

    [IsolatedRetirementSqlFact]
    public async Task CompleteResultWithoutPrincipalMappingCannotBeSent()
    {
        var fixture = await SeedAsync();
        await ConfigureResultAsync(fixture);
        await using var db = CreateDb();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var availability = new ActivitySendAvailability(db, new ActivitySendPrincipalSourceResolver(db),
            new ClosedSendCapability());
        var values = new ActivityResultValues(JsonSerializer.SerializeToElement(85), [], []);
        var result = await availability.EvaluateAsync(fixture.AssignmentId, values, default);
        Assert.False(result.CanRequestSend);
        await transaction.RollbackAsync();
    }

    [IsolatedRetirementSqlFact]
    public async Task BulkServiceSavesEligibleSqlRowAndOmitsRetiredRow()
    {
        var active = await SeedAsync(); var retired = await SeedAsync();
        await ConfigureResultAsync(active); await ConfigureResultAsync(retired);
        await using (var db = CreateDb())
            await db.ActivityAssignments.Where(row => row.Id == retired.AssignmentId)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.Status, 1));
        await using var provider = BulkProvider([active.Business, retired.Business]);
        var service = new ActivityTrackingBulkService(provider.GetRequiredService<IServiceScopeFactory>());
        var value = JsonSerializer.SerializeToElement(80);
        var request = new BulkCriterionRequest([new(active.AssignmentId, "none"), new(retired.AssignmentId, "none")], "minimumGrade", value);
        var preview = await service.PreviewAsync(active.ActorId, request, default);
        Assert.Equal("complete", preview[0].Classification);
        Assert.Equal("unavailable", preview[1].Status);
        var saved = await service.SaveAsync(active.ActorId, request, default);
        Assert.Equal("saved", saved[0].Status);
        Assert.Null(saved[0].SendStatus);
        Assert.Equal("unavailable", saved[1].Status);
        await using var verify = CreateDb();
        var result = await verify.ActivityResults.AsNoTracking().SingleAsync(row => row.AssignmentId == active.AssignmentId);
        Assert.Single(await verify.ActivityResultRevisions.AsNoTracking().Where(row => row.ResultId == result.Id).ToArrayAsync());
        Assert.False(await verify.ActivityResults.AnyAsync(row => row.AssignmentId == retired.AssignmentId));
    }

    [IsolatedRetirementSqlFact]
    public async Task BulkSendCommitsResultAndRequestTogetherWithoutDispatching()
    {
        var fixture = await SeedAsync("select");
        await ConfigureResultAsync(fixture);
        await using var provider = BulkProvider([fixture.Business], realSender: true);
        var service = new ActivityTrackingBulkService(provider.GetRequiredService<IServiceScopeFactory>());
        var operation = Guid.NewGuid();
        var request = new BulkCriterionRequest([new(fixture.AssignmentId, "none", RequestSend: true, OperationId: operation)],
            "minimumGrade", JsonSerializer.SerializeToElement(80));
        var result = Assert.Single(await service.SaveAsync(fixture.ActorId, request, default));
        Assert.Equal("saved", result.Status);
        Assert.Equal("queued", result.SendStatus);
        await using var verify = CreateDb();
        var saved = await verify.ActivityResults.AsNoTracking().SingleAsync(row => row.AssignmentId == fixture.AssignmentId);
        Assert.Single(await verify.ActivityResultRevisions.AsNoTracking().Where(row => row.ResultId == saved.Id).ToArrayAsync());
        var queued = await verify.ActivitySendRequests.AsNoTracking().SingleAsync(row => row.OperationId == operation);
        Assert.Equal("queued", queued.State);
        using var fields = JsonDocument.Parse(queued.FrozenFields);
        var principal = Assert.Single(fields.RootElement.EnumerateArray());
        Assert.Equal(JsonValueKind.Null, principal.GetProperty("fieldId").ValueKind);
        Assert.Equal(JsonValueKind.String, principal.GetProperty("value").ValueKind);
        Assert.Single(await verify.ActivitySendAssignmentBarriers.AsNoTracking().Where(row => row.AssignmentId == fixture.AssignmentId).ToArrayAsync());
        Assert.Equal("conflict", Assert.Single(await service.SaveAsync(fixture.ActorId, request, default)).Status);
        Assert.Single(await verify.ActivitySendRequests.AsNoTracking().Where(row => row.AssignmentId == fixture.AssignmentId).ToArrayAsync());
    }

    [IsolatedRetirementSqlFact]
    public async Task BulkSendUsesLinkedSpecialFieldsAndExcludesLocalFieldsAndCriterion()
    {
        var fixture = await SeedAsync("select");
        await ConfigureResultAsync(fixture);
        var special = Guid.NewGuid(); var local = Guid.NewGuid();
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var properties = new[] { new SpecialPropertyView(special, "Centro", "text", false, true, "centro", null) };
        var template = new ActivityTemplateView(1, properties, [], [new(local, "Comentario", "text", false)]);
        await using (var db = CreateDb())
        {
            var assignment = await db.ActivityAssignments.SingleAsync(row => row.Id == fixture.AssignmentId);
            assignment.TemplateSnapshot = JsonSerializer.Serialize(template, options);
            var type = await db.ActivityTypes.SingleAsync(row => row.Id == assignment.TypeId);
            type.UpdateSpecialProperties(JsonSerializer.Serialize(properties, options));
            await db.SaveChangesAsync();
        }
        ActivityResultSaved first;
        await using (var db = CreateDb())
        await using (var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            var values = new ActivityResultValues(JsonSerializer.SerializeToElement(75), [],
                [new(special, JsonSerializer.SerializeToElement("Centro sintético")), new(local, JsonSerializer.SerializeToElement("interno"))]);
            first = await new ActivityResultRepository(db, new AbsentEvidence(), new SystemClock()).StageAsync(
                new(fixture.Business.StudentId, fixture.AssignmentId, fixture.ActorId, "none", values, false), default);
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        await using var provider = BulkProvider([fixture.Business], realSender: true);
        var service = new ActivityTrackingBulkService(provider.GetRequiredService<IServiceScopeFactory>());
        var operation = Guid.NewGuid();
        var result = Assert.Single(await service.SaveAsync(fixture.ActorId,
            new([new(fixture.AssignmentId, first.Version, RequestSend: true, OperationId: operation)],
                "minimumGrade", JsonSerializer.SerializeToElement(80)), default));
        Assert.Equal("queued", result.SendStatus);
        await using var verify = CreateDb();
        var queued = await verify.ActivitySendRequests.AsNoTracking().SingleAsync(row => row.OperationId == operation);
        using var fields = JsonDocument.Parse(queued.FrozenFields);
        var frozen = fields.RootElement.EnumerateArray().ToArray();
        Assert.Equal(2, frozen.Length);
        Assert.Single(frozen, field => field.GetProperty("fieldId").ValueKind == JsonValueKind.Null);
        var linked = Assert.Single(frozen, field => field.GetProperty("fieldId").ValueKind == JsonValueKind.String);
        Assert.Equal(special, linked.GetProperty("fieldId").GetGuid());
        Assert.Equal("centro", linked.GetProperty("internalName").GetString());
        Assert.Equal("Centro sintético", linked.GetProperty("value").GetString());
    }

    [IsolatedRetirementSqlFact]
    public async Task BulkSendRejectionRollsBackBeforeSavingLocally()
    {
        var fixture = await SeedAsync();
        await ConfigureResultAsync(fixture);
        await using var provider = BulkProvider([fixture.Business], rejectAfterStage: true);
        var service = new ActivityTrackingBulkService(provider.GetRequiredService<IServiceScopeFactory>());
        var request = new BulkCriterionRequest([new(fixture.AssignmentId, "none", RequestSend: true, OperationId: Guid.NewGuid())],
            "minimumGrade", JsonSerializer.SerializeToElement(80));
        var result = Assert.Single(await service.SaveAsync(fixture.ActorId, request, default));
        Assert.Equal("saved", result.Status);
        Assert.Equal("mapping_changed", result.SendFailureCode);
        await using var verify = CreateDb();
        var saved = await verify.ActivityResults.AsNoTracking().SingleAsync(row => row.AssignmentId == fixture.AssignmentId);
        Assert.Single(await verify.ActivityResultRevisions.AsNoTracking().Where(row => row.ResultId == saved.Id).ToArrayAsync());
        Assert.False(await verify.ActivitySendRequests.AnyAsync(row => row.AssignmentId == fixture.AssignmentId));
    }

    [IsolatedRetirementSqlFact]
    public async Task BulkSendOfUnchangedValueKeepsTheExistingRevision()
    {
        var fixture = await SeedAsync("select");
        await ConfigureResultAsync(fixture);
        await using var provider = BulkProvider([fixture.Business], realSender: true);
        var service = new ActivityTrackingBulkService(provider.GetRequiredService<IServiceScopeFactory>());
        var value = JsonSerializer.SerializeToElement(80);
        Assert.Equal("saved", Assert.Single(await service.SaveAsync(fixture.ActorId,
            new([new(fixture.AssignmentId, "none")], "minimumGrade", value), default)).Status);
        await using var verify = CreateDb();
        var saved = await verify.ActivityResults.AsNoTracking().SingleAsync(row => row.AssignmentId == fixture.AssignmentId);
        var operation = Guid.NewGuid();
        var result = Assert.Single(await service.SaveAsync(fixture.ActorId,
            new([new(fixture.AssignmentId, saved.Version.ToString("D"), RequestSend: true, OperationId: operation)], "minimumGrade", value), default));
        Assert.Equal("unchanged", result.Status);
        Assert.Equal("queued", result.SendStatus);
        var replay = Assert.Single(await service.SaveAsync(fixture.ActorId,
            new([new(fixture.AssignmentId, saved.Version.ToString("D"), RequestSend: true, OperationId: operation)], "minimumGrade", value), default));
        Assert.Equal("unchanged", replay.Status);
        Assert.Equal("queued", replay.SendStatus);
        await using var scope = provider.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<IActivitySendRequestService>();
        var changedProposal = new ActivitySendProposal(operation, "saveAndSend", saved.Version.ToString("D"),
            new ActivityResultValues(JsonSerializer.SerializeToElement(81), [], []), false);
        var conflict = await Assert.ThrowsAsync<ActivityResultWriteException>(() =>
            sender.AcceptAsync(fixture.ActorId, fixture.AssignmentId, changedProposal, default));
        Assert.Equal("send_operation_conflict", conflict.Code);
        Assert.Single(await verify.ActivityResultRevisions.AsNoTracking().Where(row => row.ResultId == saved.Id).ToArrayAsync());
        Assert.Single(await verify.ActivitySendRequests.AsNoTracking().Where(row => row.OperationId == operation).ToArrayAsync());
    }

    [IsolatedRetirementSqlFact]
    public async Task BulkSendPreservesLocalResultWhenTwoRowsShareAProtectedProperty()
    {
        var fixture = await SeedAsync("select");
        await ConfigureResultAsync(fixture);
        var second = Guid.NewGuid();
        await using (var db = CreateDb())
        {
            var first = await db.ActivityAssignments.AsNoTracking().SingleAsync(row => row.Id == fixture.AssignmentId);
            var activity = Guid.NewGuid(); var now = DateTimeOffset.UtcNow;
            db.CatalogActivities.Add(new CatalogActivity(activity, first.TypeId, $"value-{activity:N}", "Otra actividad sintética", true,
                "[]", """[{"kind":"minimumGrade","minimum":70}]""", fixture.ActorId, now));
            db.ActivityAssignments.Add(new ActivityAssignmentRow { Id = second, StudentId = first.StudentId, ActivityId = activity,
                TypeId = first.TypeId, AssignedByUserId = fixture.ActorId, AssignedAtUtc = now,
                CriterionSnapshot = first.CriterionSnapshot, TemplateSnapshot = first.TemplateSnapshot });
            await db.SaveChangesAsync();
        }
        await using var provider = BulkProvider([fixture.Business], realSender: true);
        var service = new ActivityTrackingBulkService(provider.GetRequiredService<IServiceScopeFactory>());
        var request = new BulkCriterionRequest([
            new(fixture.AssignmentId, "none", RequestSend: true, OperationId: Guid.NewGuid()),
            new(second, "none", RequestSend: true, OperationId: Guid.NewGuid())], "minimumGrade", JsonSerializer.SerializeToElement(80));
        var rows = await service.SaveAsync(fixture.ActorId, request, default);
        Assert.Equal("queued", rows[0].SendStatus);
        Assert.Equal("saved", rows[1].Status);
        Assert.Equal("rejected", rows[1].SendStatus);
        Assert.Equal("send_resource_busy", rows[1].SendFailureCode);
        await using var verify = CreateDb();
        Assert.Equal(2, await verify.ActivityResults.CountAsync(row => row.AssignmentId == fixture.AssignmentId || row.AssignmentId == second));
        Assert.Single(await verify.ActivitySendRequests.AsNoTracking().Where(row => row.AssignmentId == fixture.AssignmentId || row.AssignmentId == second).ToArrayAsync());
    }

    [IsolatedRetirementSqlFact]
    public async Task BulkSaveAndConcurrentRetirementPreserveTheSavedResult()
    {
        var fixture = await SeedAsync();
        await ConfigureResultAsync(fixture);
        var hold = new HoldBeforeSave();
        await using var provider = BulkProvider([fixture.Business], hold);
        var service = new ActivityTrackingBulkService(provider.GetRequiredService<IServiceScopeFactory>());
        var request = new BulkCriterionRequest([new(fixture.AssignmentId, "none")], "minimumGrade", JsonSerializer.SerializeToElement(80));
        var saving = service.SaveAsync(fixture.ActorId, request, default);
        await hold.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
        var observed = new ObserveActorLock();
        await using var retireDb = CreateDb(commandInterceptor: observed);
        var retiring = Executor(retireDb).ExecuteAsync(new(fixture.ActorId, fixture.AssignmentId, Guid.NewGuid().ToString("D"), null), fixture.Business, default);
        await observed.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
        hold.Release.TrySetResult();
        Assert.Equal("saved", Assert.Single(await saving).Status);
        Assert.Equal("retired", (await retiring).Code);
        await using var verify = CreateDb();
        var result = await verify.ActivityResults.AsNoTracking().SingleAsync(row => row.AssignmentId == fixture.AssignmentId);
        Assert.Equal("passed", result.CriterionState);
        Assert.Single(await verify.ActivityResultRevisions.AsNoTracking().Where(row => row.ResultId == result.Id).ToArrayAsync());
    }

    [IsolatedRetirementSqlFact]
    public async Task TrackingReadsOnlyTheAuthorizedCapturedFieldFromSql()
    {
        var fixture = await SeedAsync();
        await ConfigureResultAsync(fixture);
        var field = Guid.NewGuid();
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var template = JsonSerializer.Serialize(new ActivityTemplateView(1, [], [], [new(field, "Centro", "text", false)]), options);
        await using (var db = CreateDb())
        {
            await db.ActivityAssignments.Where(row => row.Id == fixture.AssignmentId)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.TemplateSnapshot, template));
            db.ActivityResults.Add(new ActivityResultRow { Id = Guid.NewGuid(), AssignmentId = fixture.AssignmentId,
                Version = Guid.NewGuid(), CriterionState = "passed", IsComplete = true,
                Values = JsonSerializer.Serialize(new ActivityResultValues(JsonSerializer.SerializeToElement(85), [],
                    [new(field, JsonSerializer.SerializeToElement("Centro sintético"))]), options) });
            await db.SaveChangesAsync();
        }
        await using var reader = CreateDb();
        var values = await new SqlActivityTrackingResultsSource(reader, new ClosedTrackingGuard(), new AbsentEvidence()).ReadAsync(
            [fixture.AssignmentId], [new(fixture.AssignmentId, field), new(Guid.NewGuid(), field)], default);
        Assert.Equal("Centro sintético", Assert.Single(values.Fields).Value.Display);
    }

    [IsolatedRetirementSqlFact]
    public async Task BulkNoOpPreservesTheRevisionAndStillRejectsAStaleVersion()
    {
        var fixture = await SeedAsync();
        await ConfigureResultAsync(fixture);
        var values = new ActivityResultValues(JsonSerializer.SerializeToElement(85), [], []);
        ActivityResultSaved first;
        await using (var db = CreateDb())
        await using (var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            first = await new ActivityResultRepository(db, new AbsentEvidence(), new SystemClock()).StageAsync(
                new(fixture.Business.StudentId, fixture.AssignmentId, fixture.ActorId, "none", values, false), default);
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        await using (var db = CreateDb())
        await using (var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            var repository = new ActivityResultRepository(db, new AbsentEvidence(), new SystemClock());
            var unchanged = await repository.StageAsync(new(fixture.Business.StudentId, fixture.AssignmentId, fixture.ActorId,
                first.Version, values, false, true), default);
            Assert.True(unchanged.Unchanged);
            Assert.Equal(first.Version, unchanged.Version);
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        await using (var db = CreateDb())
        await using (var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            var error = await Assert.ThrowsAsync<ActivityResultWriteException>(() =>
                new ActivityResultRepository(db, new AbsentEvidence(), new SystemClock()).StageAsync(
                    new(fixture.Business.StudentId, fixture.AssignmentId, fixture.ActorId, "none", values, false, true), default));
            Assert.Equal("result_version_conflict", error.Code);
        }
        await using var verify = CreateDb();
        Assert.Single(await verify.ActivityResultRevisions.AsNoTracking().Where(row => row.ResultId == first.Id).ToArrayAsync());
    }

    [IsolatedRetirementSqlFact]
    public async Task ResultCommittedBeforeRetirementRemainsAvailableAndUnchanged()
    {
        var fixture = await SeedAsync();
        await ConfigureResultAsync(fixture);
        await using var writer = CreateDb();
        await using var transaction = await writer.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        var repository = new ActivityResultRepository(writer, new AbsentEvidence(), new SystemClock());
        var values = new ActivityResultValues(JsonSerializer.SerializeToElement(85), [], []);
        var saved = await repository.StageAsync(new(fixture.Business.StudentId, fixture.AssignmentId, fixture.ActorId, "none", values, false), default);
        var observed = new ObserveStudentLock();
        await using var retireDb = CreateDb(commandInterceptor: observed);
        var retiring = Executor(retireDb).ExecuteAsync(new(fixture.ActorId, fixture.AssignmentId, Guid.NewGuid().ToString("D"), null), fixture.Business, default);
        await observed.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
        await writer.SaveChangesAsync();
        await transaction.CommitAsync();
        Assert.Equal("retired", (await retiring).Code);
        await using var verify = CreateDb();
        var result = await verify.ActivityResults.AsNoTracking().SingleAsync(x => x.AssignmentId == fixture.AssignmentId);
        Assert.Equal(saved.Id, result.Id);
        Assert.Equal("passed", result.CriterionState);
        Assert.True(result.IsComplete);
        Assert.Single(await verify.ActivityResultRevisions.AsNoTracking().Where(x => x.ResultId == result.Id).ToArrayAsync());
    }

    [IsolatedRetirementSqlFact]
    public async Task RetiredAssignmentRejectsSubsequentResultAndCreatesNoRevision()
    {
        var fixture = await SeedAsync();
        await ConfigureResultAsync(fixture);
        await using (var retireDb = CreateDb())
            Assert.Equal("retired", (await Executor(retireDb).ExecuteAsync(new(fixture.ActorId, fixture.AssignmentId, Guid.NewGuid().ToString("D"), null), fixture.Business, default)).Code);
        await using var writer = CreateDb();
        await using var transaction = await writer.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        var repository = new ActivityResultRepository(writer, new AbsentEvidence(), new SystemClock());
        var error = await Assert.ThrowsAsync<ActivityResultWriteException>(() => repository.StageAsync(
            new(fixture.Business.StudentId, fixture.AssignmentId, fixture.ActorId, "none", new(JsonSerializer.SerializeToElement(85), [], []), false), default));
        Assert.Equal("assignment_retired", error.Code);
        Assert.False(await writer.ActivityResults.AnyAsync(x => x.AssignmentId == fixture.AssignmentId));
    }

    [IsolatedRetirementSqlFact]
    public async Task RetirementPreservesIdentityAndAntecedentAndReplaysConcurrentRequest()
    {
        var fixture = await SeedAsync();
        var request = new ActivityRetirementRequest(fixture.ActorId, fixture.AssignmentId, Guid.NewGuid().ToString("D"), "Motivo 😀");
        await using var first = CreateDb();
        await using var second = CreateDb();
        var results = await Task.WhenAll(Executor(first).ExecuteAsync(request, fixture.Business, default),
            Executor(second).ExecuteAsync(request, fixture.Business, default));
        Assert.Equal(new[] { "replayed", "retired" }, results.Select(x => x.Code).Order().ToArray());
        await using var verify = CreateDb();
        var assignment = await verify.ActivityAssignments.AsNoTracking().SingleAsync(x => x.Id == fixture.AssignmentId);
        Assert.Equal(1, assignment.Status);
        Assert.Equal("[]", assignment.CriterionSnapshot);
        Assert.False(await verify.RouteUnitLinks.AnyAsync(x => x.ActivityAssignmentId == fixture.AssignmentId));
        var record = await verify.ActivityRetirementRecords.AsNoTracking().SingleAsync(x => x.AssignmentId == fixture.AssignmentId);
        Assert.Equal(fixture.RouteAssignmentId, record.RouteAssignmentId);
        Assert.Equal(fixture.UnitId, record.ConcreteUnitId);
        Assert.Equal(request.Reason, record.Reason);
        Assert.Single(await verify.SecurityEvents.AsNoTracking().Where(x => x.Id == record.SecurityEventId &&
            x.Action == SecurityEventAction.ActivityAssignmentRetired && x.Outcome == SecurityEventOutcome.Succeeded).ToArrayAsync());
        await using var conflictDb = CreateDb();
        Assert.Equal("idempotency_conflict", (await Executor(conflictDb).ExecuteAsync(request with { Reason = "otro" }, fixture.Business, default)).Code);
        await using var anotherDb = CreateDb();
        Assert.Equal("assignment_already_retired", (await Executor(anotherDb).ExecuteAsync(request with { IdempotencyKey = "nueva" }, fixture.Business, default)).Code);
    }

    [IsolatedRetirementSqlFact]
    public async Task ConcurrentDifferentKeysProduceOneRetirementAndOneConflict()
    {
        var fixture = await SeedAsync();
        await using var first = CreateDb(); await using var second = CreateDb();
        var results = await Task.WhenAll(
            Executor(first).ExecuteAsync(new(fixture.ActorId, fixture.AssignmentId, "clave-a", null), fixture.Business, default),
            Executor(second).ExecuteAsync(new(fixture.ActorId, fixture.AssignmentId, "clave-b", null), fixture.Business, default));
        Assert.Equal(new[] { "assignment_already_retired", "retired" }, results.Select(x => x.Code).Order().ToArray());
        await using var verify = CreateDb();
        Assert.Single(await verify.ActivityRetirementRecords.AsNoTracking().Where(x => x.AssignmentId == fixture.AssignmentId).ToArrayAsync());
        Assert.Single(await verify.SecurityEvents.AsNoTracking().Where(x => x.TargetId == fixture.AssignmentId.ToString("D") &&
            x.Action == SecurityEventAction.ActivityAssignmentRetired && x.Outcome == SecurityEventOutcome.Succeeded).ToArrayAsync());
    }

    [IsolatedRetirementSqlFact]
    public async Task ConcurrentRevocationCommittedFirstDeniesRetirement()
    {
        var fixture = await SeedAsync();
        await using var revoking = CreateDb();
        await using var transaction = await revoking.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        await revoking.Accounts.Where(x => x.Id == fixture.ActorId).ExecuteUpdateAsync(x => x.SetProperty(y => y.Status, UserAccountStatus.Deactivated));
        var barrier = new ObserveActorLock();
        await using var retirementDb = CreateDb(commandInterceptor: barrier);
        var retirement = Executor(retirementDb).ExecuteAsync(new(fixture.ActorId, fixture.AssignmentId, "revoked-first", null), fixture.Business, default);
        await barrier.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.False(retirement.IsCompleted);
        await transaction.CommitAsync();
        Assert.Equal("permission_denied", (await retirement.WaitAsync(TimeSpan.FromSeconds(20))).Code);
        await using var verify = CreateDb();
        Assert.Equal(0, (await verify.ActivityAssignments.AsNoTracking().SingleAsync(x => x.Id == fixture.AssignmentId)).Status);
        Assert.True(await verify.RouteUnitLinks.AnyAsync(x => x.ActivityAssignmentId == fixture.AssignmentId));
        Assert.False(await verify.ActivityRetirementRecords.AnyAsync(x => x.AssignmentId == fixture.AssignmentId));
    }

    [IsolatedRetirementSqlFact]
    public async Task ConcurrentRetirementCommittedFirstPrecedesRevocationButReplayIsDenied()
    {
        var fixture = await SeedAsync();
        var gate = new HoldBeforeSave();
        var request = new ActivityRetirementRequest(fixture.ActorId, fixture.AssignmentId, "retired-before-revoke", null);
        await using var retirementDb = CreateDb(gate);
        var retirement = Executor(retirementDb).ExecuteAsync(request, fixture.Business, default);
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
        var barrier = new ObserveActorUpdate();
        await using var revoking = CreateDb(commandInterceptor: barrier);
        var revoke = revoking.Accounts.Where(x => x.Id == fixture.ActorId)
            .ExecuteUpdateAsync(x => x.SetProperty(y => y.Status, UserAccountStatus.Deactivated));
        await barrier.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.False(revoke.IsCompleted);
        gate.Release.TrySetResult();
        Assert.Equal("retired", (await retirement.WaitAsync(TimeSpan.FromSeconds(20))).Code);
        Assert.Equal(1, await revoke.WaitAsync(TimeSpan.FromSeconds(20)));
        await using var replay = CreateDb();
        Assert.Equal("permission_denied", (await Executor(replay).ExecuteAsync(request, fixture.Business, default)).Code);
    }

    [IsolatedRetirementSqlFact]
    public async Task FailureBeforeCommitLeavesAssignmentLinkAndAuditUnchanged()
    {
        var fixture = await SeedAsync();
        await using var db = CreateDb(new FailAfterSave());
        var executor = Executor(db);
        await Assert.ThrowsAsync<InvalidOperationException>(() => executor.ExecuteAsync(
            new(fixture.ActorId, fixture.AssignmentId, "fallo", null), fixture.Business, default));
        await using var verify = CreateDb();
        Assert.Equal(0, (await verify.ActivityAssignments.AsNoTracking().SingleAsync(x => x.Id == fixture.AssignmentId)).Status);
        Assert.True(await verify.RouteUnitLinks.AnyAsync(x => x.ActivityAssignmentId == fixture.AssignmentId));
        Assert.False(await verify.ActivityRetirementRecords.AnyAsync(x => x.AssignmentId == fixture.AssignmentId));
        Assert.False(await verify.SecurityEvents.AnyAsync(x => x.TargetId == fixture.AssignmentId.ToString("D")));
    }

    [IsolatedRetirementSqlFact]
    public async Task StudentAssignmentsIncludeTypeForDistinctActivitiesWithSameName()
    {
        var fixture = await SeedAsync();
        var sameTypeAssignment = Guid.NewGuid(); var otherTypeAssignment = Guid.NewGuid();
        await using (var db = CreateDb())
        {
            var typeId = await db.ActivityAssignments.Where(x => x.Id == fixture.AssignmentId).Select(x => x.TypeId).SingleAsync();
            var otherType = Guid.NewGuid(); var activity1 = Guid.NewGuid(); var activity2 = Guid.NewGuid();
            var now = DateTimeOffset.UtcNow;
            db.ActivityTypes.Add(new ActivityType(otherType, $"otro-{otherType:N}", $"otro-{otherType:N}", "text"));
            db.CatalogActivities.Add(new CatalogActivity(activity1, typeId, $"value-{activity1:N}", "Actividad sintética", true,
                "[]", """[{"kind":"attendance","minimum":null}]""", fixture.ActorId, now));
            db.CatalogActivities.Add(new CatalogActivity(activity2, otherType, $"value-{activity2:N}", "Actividad sintética", true,
                "[]", """[{"kind":"attendance","minimum":null}]""", fixture.ActorId, now));
            db.ActivityAssignments.Add(new ActivityAssignmentRow { Id = sameTypeAssignment, StudentId = fixture.Business.StudentId,
                ActivityId = activity1, TypeId = typeId, AssignedByUserId = fixture.ActorId, AssignedAtUtc = now,
                CriterionSnapshot = "[]", TemplateSnapshot = "{}" });
            db.ActivityAssignments.Add(new ActivityAssignmentRow { Id = otherTypeAssignment, StudentId = fixture.Business.StudentId,
                ActivityId = activity2, TypeId = otherType, AssignedByUserId = fixture.ActorId, AssignedAtUtc = now,
                CriterionSnapshot = "[]", TemplateSnapshot = "{}" });
            await db.SaveChangesAsync();
        }
        await using (var db = CreateDb())
        {
            var clock = new SystemClock();
            var auth = new BusinessAuthorizationService(new UserAccountRepository(db), new NoCoverageAuthorizationReader(), new NoopSink(), clock);
            var query = new SqlStudentActivityAssignmentsQuery(db, [new BusinessSource(fixture.Business)], auth,
                new TransactionalSecurityEventWriter(db), clock);
            var result = await query.FindAsync(fixture.ActorId, fixture.Business.StudentId, default);
            Assert.Equal("ok", result.Code);
            var items = result.Assignments!.ToDictionary(x => x.AssignmentId);
            Assert.Equal(3, items.Count);
            Assert.All(items.Values, item => Assert.Equal("Actividad sintética", item.ActivityName));
            Assert.Equal(items[fixture.AssignmentId].TypeName, items[sameTypeAssignment].TypeName);
            Assert.NotEqual(items[fixture.AssignmentId].TypeName, items[otherTypeAssignment].TypeName);
        }
    }

    [IsolatedRetirementSqlFact]
    public async Task RetiredAssignmentIsVisibleInAuthorizedHistoryButNotAfterAccessRevocation()
    {
        var fixture = await SeedAsync();
        var request = new ActivityRetirementRequest(fixture.ActorId, fixture.AssignmentId, "history", "Duplicada");
        await using (var db = CreateDb())
            Assert.Equal("retired", (await Executor(db).ExecuteAsync(request, fixture.Business, default)).Code);
        await using (var db = CreateDb())
        {
            var clock = new SystemClock();
            var auth = new BusinessAuthorizationService(new UserAccountRepository(db), new NoCoverageAuthorizationReader(), new NoopSink(), clock);
            var query = new SqlStudentActivityAssignmentsQuery(db, [new BusinessSource(fixture.Business)], auth,
                new TransactionalSecurityEventWriter(db), clock);
            var result = await query.FindAsync(fixture.ActorId, fixture.Business.StudentId, default);
            Assert.Equal("ok", result.Code);
            var item = Assert.Single(result.Assignments!);
            Assert.Equal(fixture.AssignmentId, item.AssignmentId);
            Assert.StartsWith("tipo-", item.TypeName);
            Assert.False(item.IsActive);
            Assert.Equal("Duplicada", item.RetirementReason);
            Assert.NotEqual(default, item.AssignedAtUtc);
            Assert.Equal($"{fixture.ActorId:N}@example.invalid", item.AssignedBy);
            Assert.Equal($"{fixture.ActorId:N}@example.invalid", item.RetiredBy);
            Assert.NotNull(item.RetiredAtUtc);
            Assert.Equal(fixture.RouteAssignmentId, item.PreviousRouteAssignmentId);
            Assert.Equal(fixture.UnitId, item.PreviousUnitId);
            Assert.Equal("activity", item.PreviousUnitKind);
            Assert.Equal("Actividad sintética", item.PreviousUnitName);
            var assignedRoute = Assert.Single(result.RouteAssignments!);
            Assert.Equal(fixture.RouteAssignmentId, assignedRoute.RouteAssignmentId);
            Assert.Equal($"{fixture.ActorId:N}@example.invalid", assignedRoute.AssignedBy);
            Assert.Equal(fixture.RouteAssignmentId, result.CurrentRoute!.RouteAssignmentId);
            var currentRoute = await db.RouteAssignments.AsNoTracking().SingleAsync(x => x.Id == fixture.RouteAssignmentId);
            Assert.Equal(Convert.ToBase64String(currentRoute.Version), result.CurrentRoute.Version);
        }
        await using (var db = CreateDb())
        {
            var account = await db.Accounts.SingleAsync(x => x.Id == fixture.ActorId);
            account.Status = UserAccountStatus.Deactivated;
            await db.SaveChangesAsync();
        }
        await using var revoked = CreateDb();
        Assert.Equal("permission_denied", (await Executor(revoked).ExecuteAsync(request, fixture.Business, default)).Code);
    }

    [IsolatedRetirementSqlFact]
    public async Task RouteQueryProvidesLinkedAssignmentIdentityAndLeavesConcreteUnitInUnderlyingRoute()
    {
        var fixture = await SeedAsync();
        async Task<StudentRouteQueryResult> ReadRoute()
        {
            await using var db = CreateDb();
            var clock = new SystemClock();
            var auth = new BusinessAuthorizationService(new UserAccountRepository(db), new NoCoverageAuthorizationReader(), new NoopSink(), clock);
            return await new SqlStudentRouteQuery(db, [new BusinessSource(fixture.Business)], auth,
                new TransactionalSecurityEventWriter(db), clock).FindAsync(fixture.ActorId, fixture.Business.StudentId, default);
        }
        var before = await ReadRoute();
        var linked = Assert.Single(before.Route!.Units);
        Assert.Equal(fixture.AssignmentId, linked.LinkedActivityAssignmentId);
        Assert.False(linked.IsReserved);
        Assert.False(linked.IsExplicitlyExcluded);
        await using (var db = CreateDb())
            Assert.Equal("retired", (await Executor(db).ExecuteAsync(new(fixture.ActorId, fixture.AssignmentId, "route-query", null), fixture.Business, default)).Code);
        var after = await ReadRoute();
        var pending = Assert.Single(after.Route!.Units);
        Assert.Equal(fixture.UnitId, pending.UnitId);
        Assert.Null(pending.LinkedActivityAssignmentId);
        Assert.Null(pending.LinkedActivityName);
    }

    [IsolatedRetirementSqlFact]
    public async Task HistoricalRouteLinkIsPreservedWhenThereIsNoCurrentRoute()
    {
        var fixture = await SeedAsync();
        await using (var setup = CreateDb())
        {
            var route = await setup.RouteAssignments.SingleAsync(x => x.Id == fixture.RouteAssignmentId);
            route.Status = 1;
            await setup.SaveChangesAsync();
        }
        await using (var db = CreateDb())
            Assert.Equal("retired", (await Executor(db).ExecuteAsync(new(fixture.ActorId, fixture.AssignmentId, "sin-ruta", null), fixture.Business, default)).Code);
        await using var verify = CreateDb();
        Assert.True(await verify.RouteUnitLinks.AnyAsync(x => x.RouteAssignmentId == fixture.RouteAssignmentId && x.ActivityAssignmentId == fixture.AssignmentId));
        var evidence = await verify.ActivityRetirementRecords.SingleAsync(x => x.AssignmentId == fixture.AssignmentId);
        Assert.Null(evidence.RouteAssignmentId);
        Assert.Null(evidence.ConcreteUnitId);
    }

    [IsolatedRetirementSqlFact]
    public async Task HistoricalBusinessIsDeniedAndAuditedWithoutMutation()
    {
        var fixture = await SeedAsync();
        await using (var db = CreateDb())
            Assert.Equal("permission_denied", (await Executor(db).ExecuteAsync(new(fixture.ActorId, fixture.AssignmentId, "denegada", null),
                fixture.Business with { State = BusinessLifecycleState.Graduated }, default)).Code);
        await using var verify = CreateDb();
        Assert.Equal(0, (await verify.ActivityAssignments.AsNoTracking().SingleAsync(x => x.Id == fixture.AssignmentId)).Status);
        Assert.True(await verify.RouteUnitLinks.AnyAsync(x => x.ActivityAssignmentId == fixture.AssignmentId));
        Assert.False(await verify.ActivityRetirementRecords.AnyAsync(x => x.AssignmentId == fixture.AssignmentId));
        Assert.True(await verify.SecurityEvents.AnyAsync(x => x.ActorAccountId == fixture.ActorId &&
            x.Action == SecurityEventAction.BusinessMutationDecision && x.Outcome == SecurityEventOutcome.Denied));
    }

    [IsolatedRetirementSqlFact]
    public async Task SqlStoresFiveHundredSupplementaryCharactersAndComparesEmptyReasonExactly()
    {
        var first = await SeedAsync();
        var longReason = string.Concat(Enumerable.Repeat("😀", 500));
        await using (var db = CreateDb())
            Assert.Equal("retired", (await Executor(db).ExecuteAsync(new(first.ActorId, first.AssignmentId, "unicode", longReason), first.Business, default)).Code);
        await using (var verify = CreateDb())
            Assert.Equal(longReason, (await verify.ActivityRetirementRecords.SingleAsync(x => x.AssignmentId == first.AssignmentId)).Reason);
        var second = await SeedAsync();
        var request = new ActivityRetirementRequest(second.ActorId, second.AssignmentId, "empty", null);
        await using (var db = CreateDb())
            Assert.Equal("retired", (await Executor(db).ExecuteAsync(request, second.Business, default)).Code);
        await using var replay = CreateDb();
        Assert.Equal("idempotency_conflict", (await Executor(replay).ExecuteAsync(request with { Reason = "" }, second.Business, default)).Code);
    }

    [IsolatedRetirementSqlFact]
    public async Task ManualUnlinkCommittedFirstIsObservedByRetirement()
    {
        var fixture = await SeedAsync();
        await using var manual = CreateDb();
        var route = await manual.RouteAssignments.AsNoTracking().SingleAsync(x => x.Id == fixture.RouteAssignmentId);
        await using var transaction = await manual.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        await ManualRepository(manual).StageAsync(new(fixture.ActorId, route.Id, fixture.UnitId,
            Convert.ToBase64String(route.Version), null), fixture.Business.StudentId, default);
        await manual.SaveChangesAsync();
        var barrier = new ObserveStudentLock();
        await using var retirementDb = CreateDb(commandInterceptor: barrier);
        var retirement = Executor(retirementDb).ExecuteAsync(new(fixture.ActorId, fixture.AssignmentId, "unlink-first", null), fixture.Business, default);
        await barrier.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.False(retirement.IsCompleted);
        await transaction.CommitAsync();
        Assert.Equal("retired", (await retirement.WaitAsync(TimeSpan.FromSeconds(20))).Code);
        await using var verify = CreateDb();
        var record = await verify.ActivityRetirementRecords.AsNoTracking().SingleAsync(x => x.AssignmentId == fixture.AssignmentId);
        Assert.Null(record.RouteAssignmentId);
        Assert.True(await verify.RouteActivityExclusions.AnyAsync(x => x.RouteAssignmentId == route.Id));
        Assert.False(await verify.RouteUnitLinks.AnyAsync(x => x.ActivityAssignmentId == fixture.AssignmentId));
    }

    [IsolatedRetirementSqlFact]
    public async Task RetirementCommittedFirstRejectsStaleManualUnlink()
    {
        var fixture = await SeedAsync();
        await using var reader = CreateDb();
        var version = (await reader.RouteAssignments.AsNoTracking().SingleAsync(x => x.Id == fixture.RouteAssignmentId)).Version;
        var gate = new HoldBeforeSave();
        await using var retiringDb = CreateDb(gate);
        var retiring = Executor(retiringDb).ExecuteAsync(new(fixture.ActorId, fixture.AssignmentId, "retire-first", null), fixture.Business, default);
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
        var barrier = new ObserveStudentLock();
        await using var manual = CreateDb(commandInterceptor: barrier);
        await using var transaction = await manual.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        var unlink = ManualRepository(manual).StageAsync(new(fixture.ActorId, fixture.RouteAssignmentId, fixture.UnitId,
            Convert.ToBase64String(version), null), fixture.Business.StudentId, default);
        await barrier.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.False(unlink.IsCompleted);
        gate.Release.TrySetResult();
        Assert.Equal("retired", (await retiring.WaitAsync(TimeSpan.FromSeconds(20))).Code);
        var error = await Assert.ThrowsAsync<RouteLinkingException>(() => unlink.WaitAsync(TimeSpan.FromSeconds(20)));
        Assert.Equal("route_changed", error.Code);
    }

    [IsolatedRetirementSqlFact]
    public async Task RouteReassignmentCommittedFirstIsObservedByRetirement()
    {
        var fixture = await SeedAsync();
        var write = await PrepareReplacementAsync(fixture);
        await using var writer = CreateDb();
        await using var transaction = await writer.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        await new RouteAssignmentRepository(writer, new SqlRouteVersionLock(writer)).StageAsync(write, default);
        await writer.SaveChangesAsync();
        var barrier = new ObserveStudentLock();
        await using var retiringDb = CreateDb(commandInterceptor: barrier);
        var retiring = Executor(retiringDb).ExecuteAsync(new(fixture.ActorId, fixture.AssignmentId, "assign-first", null), fixture.Business, default);
        await barrier.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.False(retiring.IsCompleted);
        await transaction.CommitAsync();
        Assert.Equal("retired", (await retiring.WaitAsync(TimeSpan.FromSeconds(20))).Code);
        await using var verify = CreateDb();
        var evidence = await verify.ActivityRetirementRecords.AsNoTracking().SingleAsync(x => x.AssignmentId == fixture.AssignmentId);
        Assert.Equal(write.Route.Id, evidence.RouteAssignmentId);
        Assert.True(await verify.RouteUnitLinks.AnyAsync(x => x.RouteAssignmentId == fixture.RouteAssignmentId && x.ActivityAssignmentId == fixture.AssignmentId));
        Assert.False(await verify.RouteUnitLinks.AnyAsync(x => x.RouteAssignmentId == write.Route.Id && x.ActivityAssignmentId == fixture.AssignmentId));
    }

    [IsolatedRetirementSqlFact]
    public async Task RetirementCommittedFirstRejectsStaleRouteReassignment()
    {
        var fixture = await SeedAsync();
        var write = await PrepareReplacementAsync(fixture);
        var gate = new HoldBeforeSave();
        await using var retiringDb = CreateDb(gate);
        var retiring = Executor(retiringDb).ExecuteAsync(new(fixture.ActorId, fixture.AssignmentId, "retire-before-assignment", null), fixture.Business, default);
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
        var barrier = new ObserveStudentLock();
        await using var writer = CreateDb(commandInterceptor: barrier);
        await using var transaction = await writer.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        var assignment = new RouteAssignmentRepository(writer, new SqlRouteVersionLock(writer)).StageAsync(write, default);
        await barrier.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.False(assignment.IsCompleted);
        gate.Release.TrySetResult();
        Assert.Equal("retired", (await retiring.WaitAsync(TimeSpan.FromSeconds(20))).Code);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => assignment.WaitAsync(TimeSpan.FromSeconds(20)));
        Assert.Contains("no está activa", error.Message);
        await using var verify = CreateDb();
        Assert.False(await verify.RouteAssignments.AsNoTracking().AnyAsync(x => x.Id == write.Route.Id));
    }

    [IsolatedRetirementSqlFact]
    public async Task ConfigurationRevalidatesAfterConcurrentRetirement()
    {
        var fixture = await SeedAsync();
        await using var reader = CreateDb();
        var activityId = (await reader.ActivityAssignments.AsNoTracking().SingleAsync(x => x.Id == fixture.AssignmentId)).ActivityId;
        var revision = (await reader.CatalogActivities.AsNoTracking().SingleAsync(x => x.Id == activityId)).Version;
        await using (var before = CreateDb())
            Assert.Equal(Hub.Business.Activities.ActivityConfigurationWriteResult.Assigned,
                await new ActivityCatalogRepository(before, new SystemClock()).UpdateAsync(activityId, revision, "[]", "[]", fixture.ActorId, default));
        var gate = new HoldBeforeSave();
        await using var retiringDb = CreateDb(gate);
        var retiring = Executor(retiringDb).ExecuteAsync(new(fixture.ActorId, fixture.AssignmentId, "before-config", null), fixture.Business, default);
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
        var barrier = new ObserveActiveAssignments();
        await using var editor = CreateDb(commandInterceptor: barrier);
        var editing = new ActivityCatalogRepository(editor, new SystemClock()).UpdateAsync(activityId, revision, "[]",
            """[{"kind":"passFail","minimum":null}]""", fixture.ActorId, default);
        await barrier.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.False(editing.IsCompleted);
        gate.Release.TrySetResult();
        Assert.Equal("retired", (await retiring.WaitAsync(TimeSpan.FromSeconds(20))).Code);
        var result = await editing.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Contains(result, new[] { Hub.Business.Activities.ActivityConfigurationWriteResult.Assigned,
            Hub.Business.Activities.ActivityConfigurationWriteResult.Saved });
        if (result == Hub.Business.Activities.ActivityConfigurationWriteResult.Assigned)
        {
            // La lectura puede observar el estado activo antes del commit y denegar de forma conservadora.
            await using var retry = CreateDb();
            Assert.Equal(Hub.Business.Activities.ActivityConfigurationWriteResult.Saved,
                await new ActivityCatalogRepository(retry, new SystemClock()).UpdateAsync(activityId, revision, "[]",
                    """[{"kind":"passFail","minimum":null}]""", fixture.ActorId, default));
        }
        await using var verify = CreateDb();
        Assert.Equal("[]", (await verify.ActivityAssignments.AsNoTracking().SingleAsync(x => x.Id == fixture.AssignmentId)).CriterionSnapshot);
    }

    private static SqlActivityRetirementExecutor Executor(HubDbContext db, ITransactionalSecurityEventWriter? audit = null)
    {
        var clock = new SystemClock();
        var auth = new BusinessAuthorizationService(new UserAccountRepository(db), new NoCoverageAuthorizationReader(), new NoopSink(), clock);
        return new(db, auth, audit ?? new TransactionalSecurityEventWriter(db), clock);
    }

    private static ServiceProvider BulkProvider(IEnumerable<AssignmentBusinessContext> contexts, ISaveChangesInterceptor? interceptor = null,
        bool realSender = false, bool rejectAfterStage = false)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => CreateDb(interceptor));
        services.AddSingleton<IAssignmentBusinessContextSource>(new FixedContexts(contexts));
        services.AddSingleton<IClock, SystemClock>();
        services.AddSingleton<ISyncEvidenceReader, AbsentEvidence>();
        services.AddSingleton<IActivityResultSessionValidator, AlwaysValidResultSession>();
        services.AddScoped<ITransactionalSecurityEventWriter, TransactionalSecurityEventWriter>();
        services.AddScoped(provider => new BusinessAuthorizationService(new UserAccountRepository(provider.GetRequiredService<HubDbContext>()),
            new NoCoverageAuthorizationReader(), new NoopSink(), provider.GetRequiredService<IClock>()));
        services.AddScoped<IRouteAssignmentMutationAuthorizer, SqlRouteAssignmentMutationAuthorizer>();
        services.AddScoped<IActivityResultRepository, ActivityResultRepository>();
        services.AddScoped<IActivityResultQuery, ActivityResultQuery>();
        services.AddScoped<IBulkActivityResultMutationAuthorizer, ActivityResultMutationAuthorizer>();
        if (realSender || rejectAfterStage)
        {
            services.AddScoped<IActivitySendRequestService, SendRequestService>();
            if (rejectAfterStage) services.AddScoped<IActivitySendRequestStore, RejectAfterStageStore>();
            else
            {
                services.AddScoped<ActivitySendDestinationResolver>();
                services.AddScoped<ActivitySendPrincipalSourceResolver>();
                services.AddScoped<IActivitySendMappingApproval, ConfiguredActivitySendMappingApproval>();
                services.AddScoped<IActivitySendRequestStore, ActivitySendRequestStore>();
            }
        }
        return services.BuildServiceProvider();
    }

    private static HubDbContext CreateDb(ISaveChangesInterceptor? interceptor = null, IDbCommandInterceptor? commandInterceptor = null)
    {
        var connection = Environment.GetEnvironmentVariable("HUB_RUT05_TEST_CONNECTION")!;
        var builder = new SqlConnectionStringBuilder(connection);
        Assert.Matches("^HubRut05Test_[A-Za-z0-9]+$", builder.InitialCatalog);
        var localExpress = Environment.GetEnvironmentVariable("HUB_RUT05_ALLOW_LOCAL_SQL_EXPRESS") == "1" &&
            string.Equals(builder.DataSource, @".\SQLEXPRESS", StringComparison.OrdinalIgnoreCase) && builder.IntegratedSecurity;
        Assert.True(localExpress || builder.DataSource.StartsWith("127.0.0.1,", StringComparison.Ordinal));
        var options = new DbContextOptionsBuilder<HubDbContext>().UseSqlServer(connection);
        if (interceptor is not null) options.AddInterceptors(interceptor);
        if (commandInterceptor is not null) options.AddInterceptors(commandInterceptor);
        return new HubDbContext(options.Options);
    }

    private static async Task<Fixture> SeedAsync(string propertyType = "text")
    {
        await using var db = CreateDb();
        var actor = Guid.NewGuid(); var student = Guid.NewGuid(); var type = Guid.NewGuid(); var activity = Guid.NewGuid();
        var route = Guid.NewGuid(); var version = Guid.NewGuid(); var unit = Guid.NewGuid();
        var routeAssignment = Guid.NewGuid(); var assignment = Guid.NewGuid(); var now = DateTimeOffset.UtcNow;
        db.Accounts.Add(new UserAccount { Id = actor, Email = $"{actor:N}@example.invalid", Role = UserRole.SuperAdmin,
            Status = UserAccountStatus.Active, PasswordHash = "synthetic", CreatedAtUtc = now });
        db.Students.Add(new StudentRecord(student, $"deal-{student:N}", $"contact-{student:N}"));
        db.ActivityTypes.Add(new ActivityType(type, $"tipo-{type:N}", $"tipo-{type:N}", propertyType));
        db.CatalogActivities.Add(new CatalogActivity(activity, type, $"value-{activity:N}", "Actividad sintética", true, "[]", """[{"kind":"attendance","minimum":null}]""", actor, now));
        db.Routes.Add(new Route(route, actor, now));
        db.RouteVersions.Add(new RouteVersion(version, route, 1, "Ruta sintética", true, null, actor, now));
        db.RouteVersionActivities.Add(new RouteVersionActivity(unit, version, activity, 1));
        db.RouteAssignments.Add(new RouteAssignmentRow { Id = routeAssignment, StudentId = student, RouteVersionId = version,
            CreatedByUserId = actor, CreatedAtUtc = now });
        db.ActivityAssignments.Add(new ActivityAssignmentRow { Id = assignment, StudentId = student, ActivityId = activity,
            TypeId = type, AssignedByUserId = actor, AssignedAtUtc = now, CriterionSnapshot = "[]", TemplateSnapshot = "{}" });
        db.RouteUnitLinks.Add(new RouteUnitLinkRow { Id = Guid.NewGuid(), RouteAssignmentId = routeAssignment, StudentId = student,
            RouteVersionId = version, ActivityAssignmentId = assignment, ActivityId = activity, TypeId = type, ConcreteUnitId = unit });
        await db.SaveChangesAsync();
        return new(actor, assignment, routeAssignment, unit, new(student, BusinessLifecycleState.Active, null, "synthetic"));
    }

    private sealed record Fixture(Guid ActorId, Guid AssignmentId, Guid RouteAssignmentId, Guid UnitId, AssignmentBusinessContext Business);
    private static async Task ConfigureResultAsync(Fixture fixture)
    {
        await using var db = CreateDb();
        await db.ActivityAssignments.Where(x => x.Id == fixture.AssignmentId).ExecuteUpdateAsync(x => x
            .SetProperty(y => y.CriterionSnapshot, """[{"kind":"minimumGrade","minimum":70}]""")
            .SetProperty(y => y.TemplateSnapshot, """{"schemaVersion":1,"specialProperties":[],"modules":[],"localFields":[]}"""));
    }
    private sealed class AbsentEvidence : ISyncEvidenceReader
    {
        public Task<SyncEvidenceReadResult> ReadAsync(Guid assignmentId, CancellationToken cancellationToken) =>
            Task.FromResult(SyncEvidenceReadResult.AuthoritativeAbsent());
    }
    private sealed class RejectAfterStageStore(IActivityResultRepository results) : IActivitySendRequestStore
    {
        public Task<Guid?> FindStudentIdAsync(Guid assignmentId, CancellationToken token) => results.FindStudentIdAsync(assignmentId, token);
        public async Task<ActivitySendAccepted> StageAsync(ActivitySendWrite request, CancellationToken token)
        {
            await results.StageAsync(new(request.StudentId, request.AssignmentId, request.ActorId, request.Proposal.Version,
                request.Proposal.Values!, request.Proposal.CorrectionConfirmed), token);
            throw new ActivityResultWriteException("mapping_changed");
        }
    }
    private sealed class ClosedSendCapability : ISyncCapabilityStateReader
    {
        public Task<SyncCapabilityState> ReadLockedAsync(CancellationToken cancellationToken) =>
            Task.FromResult(SyncCapabilityState.ClosedWithoutConfirmations);
    }
    private sealed class ClosedTrackingGuard : ISyncCapabilityStateReader
    {
        public Task<SyncCapabilityState> ReadLockedAsync(CancellationToken cancellationToken) => Task.FromResult(SyncCapabilityState.ClosedWithoutConfirmations);
    }
    private sealed class AlwaysValidResultSession : IActivityResultSessionValidator
    {
        public Task<bool> IsValidAsync(Guid actorId, CancellationToken token) => Task.FromResult(true);
    }
    private sealed class FixedContexts(IEnumerable<AssignmentBusinessContext> contexts) : IAssignmentBusinessContextSource
    {
        private readonly Dictionary<Guid, AssignmentBusinessContext> _contexts = contexts.ToDictionary(context => context.StudentId);
        public Task<AssignmentBusinessContext?> FindCurrentAsync(Guid actorId, Guid studentId, CancellationToken token) =>
            Task.FromResult(_contexts.GetValueOrDefault(studentId));
    }
    private sealed class NoopSink : ISecurityEventSink
    {
        public Task WriteAsync(SecurityEvent securityEvent, CancellationToken cancellationToken) => Task.CompletedTask;
    }
    private sealed class FailAfterSave : SaveChangesInterceptor
    {
        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result,
            CancellationToken cancellationToken = default) => throw new InvalidOperationException("Fallo sintético antes del commit.");
    }
    private static ManualRouteLinkRepository ManualRepository(HubDbContext db)
    {
        var clock = new SystemClock();
        return new(db, clock, new TransactionalSecurityEventWriter(db), new ActivityCatalogRepository(db, clock), new ActivityAssignmentSnapshotFactory());
    }
    private static async Task<RouteAssignmentWriteSet> PrepareReplacementAsync(Fixture fixture)
    {
        await using var db = CreateDb();
        var current = await db.RouteAssignments.AsNoTracking().SingleAsync(x => x.Id == fixture.RouteAssignmentId);
        var version = await db.RouteVersions.AsNoTracking().SingleAsync(x => x.Id == current.RouteVersionId);
        var assignment = await db.ActivityAssignments.AsNoTracking().SingleAsync(x => x.Id == fixture.AssignmentId);
        var catalog = await db.CatalogActivities.AsNoTracking().SingleAsync(x => x.Id == assignment.ActivityId);
        var newVersion = new RouteVersion(Guid.NewGuid(), version.RouteId, 2, "Ruta sintética dos", true, version.Id, fixture.ActorId, DateTimeOffset.UtcNow);
        var unit = new RouteVersionActivity(Guid.NewGuid(), newVersion.Id, assignment.ActivityId, 1);
        db.RouteVersions.Add(newVersion); db.RouteVersionActivities.Add(unit); await db.SaveChangesAsync();
        var route = new RouteAssignment(Guid.NewGuid(), fixture.Business.StudentId, newVersion.Id, fixture.ActorId, DateTimeOffset.UtcNow);
        return new(route, Convert.ToBase64String(newVersion.Version), current.Id, [],
            [new RouteUnitLink(route.Id, unit.Id, RouteLinkKind.Activity, fixture.AssignmentId)], [],
            new Dictionary<Guid, string> { [catalog.Id] = Convert.ToBase64String(catalog.Version) });
    }
    private sealed class HoldBeforeSave : SaveChangesInterceptor
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        { Entered.TrySetResult(); await Release.Task.WaitAsync(TimeSpan.FromSeconds(20), cancellationToken); return result; }
    }
    private abstract class ObserveCommand : DbCommandInterceptor
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected abstract bool Matches(string text);
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        { if (Matches(command.CommandText)) Entered.TrySetResult(); return ValueTask.FromResult(result); }
    }
    private sealed class ObserveStudentLock : ObserveCommand
    { protected override bool Matches(string text) => text.Contains("[STUDENT] WITH (UPDLOCK, HOLDLOCK)", StringComparison.Ordinal); }
    private sealed class ObserveActorLock : ObserveCommand
    { protected override bool Matches(string text) => text.Contains("[APP_USER] WITH (UPDLOCK, HOLDLOCK)", StringComparison.Ordinal); }
    private sealed class ObserveActorUpdate : DbCommandInterceptor
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("UPDATE", StringComparison.OrdinalIgnoreCase) && command.CommandText.Contains("[APP_USER]", StringComparison.Ordinal))
                Entered.TrySetResult();
            return ValueTask.FromResult(result);
        }
    }
    private sealed class ObserveActiveAssignments : ObserveCommand
    { protected override bool Matches(string text) => text.Contains("[ACTIVITY_ASSIGNMENT]", StringComparison.Ordinal) && text.Contains("EXISTS", StringComparison.OrdinalIgnoreCase); }
    private sealed class BusinessSource(AssignmentBusinessContext business) : IAssignmentBusinessContextSource
    {
        public Task<AssignmentBusinessContext?> FindCurrentAsync(Guid actorId, Guid studentId, CancellationToken cancellationToken) =>
            Task.FromResult<AssignmentBusinessContext?>(business);
    }
}
