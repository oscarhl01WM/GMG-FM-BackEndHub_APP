using System.Text.Json;
using System.Data;
using System.Data.Common;
using Hub.Api.Observability;
using Hub.Business.Activities;
using Hub.Business.ActivityResults;
using Hub.Business.Authorization;
using Hub.Business.Identity;
using Hub.Business.RouteAssignments;
using Hub.Models.Activities;
using Hub.Models.ActivityTypes;
using Hub.Models.Enums;
using Hub.Models.Identity;
using Hub.Models.Routes;
using Hub.Models.Students;
using Hub.Repositories.ActivityResults;
using Hub.Repositories.Identity;
using Hub.Repositories.Persistence;
using Hub.Repositories.RouteAssignments;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace Hub.UnitTests.RouteAssignments;

public sealed class RouteProgressSqlFactAttribute : FactAttribute
{
    public RouteProgressSqlFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("HUB_RUT06_TEST_CONNECTION")))
            Skip = "Requiere SQL sintético aislado para RUT-06.";
    }
}

public sealed partial class RouteProgressSqlTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static string Json<T>(T value) => JsonSerializer.Serialize(value, JsonOptions);

    [RouteProgressSqlFact]
    public async Task SerializesReadsWithResultWritesInBothOrders()
    {
        var actor = Guid.NewGuid(); var student = Guid.NewGuid(); var noRoute = Guid.NewGuid();
        var typeId = Guid.NewGuid(); var activityId = Guid.NewGuid(); var extraId = Guid.NewGuid();
        var routeId = Guid.NewGuid(); var versionId = Guid.NewGuid(); var routeAssignmentId = Guid.NewGuid();
        var unitId = Guid.NewGuid(); var requirementId = Guid.NewGuid(); var assignmentId = Guid.NewGuid(); var extraAssignment = Guid.NewGuid();
        var resultVersion = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var criterion = Json(new[] { new ActivityCriterion("minimumGrade", 70) });
        var template = Json(new ActivityTemplateView(1, [], [], []));
        var approved = Json(new ActivityResultValues(JsonSerializer.SerializeToElement(80), [], []));
        var failed = Json(new ActivityResultValues(JsonSerializer.SerializeToElement(30), [], []));
        await using (var seed = Database())
        {
            var guard = await seed.SyncCapabilityStates.SingleAsync(row => row.Id == 1);
            guard.State = (int)SyncCapabilityState.ClosedWithoutConfirmations;
            seed.Accounts.Add(new UserAccount { Id = actor, Email = $"{actor:N}@example.invalid", Role = UserRole.SuperAdmin,
                Status = UserAccountStatus.Active, PasswordHash = "synthetic", CreatedAtUtc = now });
            seed.Students.AddRange(new StudentRecord(student, $"deal-{student:N}", $"contact-{student:N}"),
                new StudentRecord(noRoute, $"deal-{noRoute:N}", $"contact-{noRoute:N}"));
            seed.ActivityTypes.Add(new ActivityType(typeId, $"type-{typeId:N}", $"type-{typeId:N}", "text"));
            seed.CatalogActivities.AddRange(new CatalogActivity(activityId, typeId, $"activity-{activityId:N}", "Actividad", true, "[]", criterion, actor, now),
                new CatalogActivity(extraId, typeId, $"activity-{extraId:N}", "Adicional", true, "[]", criterion, actor, now));
            seed.Routes.Add(new Route(routeId, actor, now));
            seed.RouteVersions.Add(new RouteVersion(versionId, routeId, 1, "Ruta sintética", true, null, actor, now));
            seed.RouteVersionActivities.Add(new RouteVersionActivity(unitId, versionId, activityId, 1));
            seed.RouteVersionRequirements.AddRange(new RouteVersionRequirement(requirementId, versionId, typeId, 1),
                new RouteVersionRequirement(Guid.NewGuid(), versionId, typeId, 2));
            seed.RouteAssignments.Add(new RouteAssignmentRow { Id = routeAssignmentId, StudentId = student,
                RouteVersionId = versionId, CreatedByUserId = actor, CreatedAtUtc = now });
            seed.ActivityAssignments.AddRange(new ActivityAssignmentRow { Id = assignmentId, StudentId = student,
                    ActivityId = activityId, TypeId = typeId, AssignedByUserId = actor, AssignedAtUtc = now,
                    CriterionSnapshot = criterion, TemplateSnapshot = template },
                new ActivityAssignmentRow { Id = extraAssignment, StudentId = student, ActivityId = extraId, TypeId = typeId,
                    AssignedByUserId = actor, AssignedAtUtc = now, CriterionSnapshot = criterion, TemplateSnapshot = template });
            seed.RouteUnitLinks.Add(new RouteUnitLinkRow { Id = Guid.NewGuid(), RouteAssignmentId = routeAssignmentId,
                StudentId = student, RouteVersionId = versionId, ActivityAssignmentId = assignmentId,
                ActivityId = activityId, TypeId = typeId, ConcreteUnitId = unitId });
            seed.ActivityResults.AddRange(new ActivityResultRow { Id = Guid.NewGuid(), AssignmentId = assignmentId,
                    Version = resultVersion, Values = approved, CriterionState = "passed" },
                new ActivityResultRow { Id = Guid.NewGuid(), AssignmentId = extraAssignment,
                    Version = Guid.NewGuid(), Values = failed, CriterionState = "failed" });
            await seed.SaveChangesAsync();
        }

        await using var reader = Database();
        var gate = new PausingGuard(new SqlSyncCapabilityStateReader(reader));
        var source = Source(reader, gate, new ValidSession());
        var reading = source.ReadAsync(actor, [student, noRoute], default);
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
        var writerLock = new ObserveStudentLock();
        await using var writer = Database(writerLock);
        await using var writerTransaction = await writer.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        var writerGuard = new SqlSyncCapabilityStateReader(writer);
        var repository = new ActivityResultRepository(writer, new SyncEvidenceReader(writer, writerGuard, new SyntheticSafety()), new SystemClock());
        var saving = repository.StageAsync(new(student, assignmentId, actor, resultVersion.ToString("D"),
            new ActivityResultValues(JsonSerializer.SerializeToElement(30), [], []), false), default);
        await writerLock.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
        gate.Release.SetResult();
        var previous = await reading;
        await saving;
        await writer.SaveChangesAsync();
        await writerTransaction.CommitAsync();
        Assert.Equal(new RouteProgressValue("available", 1, 3, 33.33m), previous[student].RouteProgress);
        Assert.Equal("green", previous[student].TrackingStatus);
        Assert.Equal("no_route", previous[noRoute].TrackingStatus);
        Assert.Equal(new CurrentRouteValue("available", "Ruta sintética", versionId, 1), previous[student].CurrentRoute);
        Assert.Equal(new CurrentRouteValue("no_route", null), previous[noRoute].CurrentRoute);

        await using var next = Database();
        var current = await Source(next, new SqlSyncCapabilityStateReader(next), new ValidSession()).ReadAsync(actor, [student], default);
        Assert.Equal(0, current[student].RouteProgress.Completed);
        Assert.Equal("red", current[student].TrackingStatus);

        var failedVersion = await next.ActivityResults.AsNoTracking().Where(row => row.AssignmentId == assignmentId)
            .Select(row => row.Version).SingleAsync();
        await using var firstWriter = Database();
        await using var firstTransaction = await firstWriter.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        var firstGuard = new SqlSyncCapabilityStateReader(firstWriter);
        var firstRepository = new ActivityResultRepository(firstWriter,
            new SyncEvidenceReader(firstWriter, firstGuard, new SyntheticSafety()), new SystemClock());
        await firstRepository.StageAsync(new(student, assignmentId, actor, failedVersion.ToString("D"),
            new ActivityResultValues(JsonSerializer.SerializeToElement(80), [], []), false), default);
        var readerLock = new ObserveStudentLock();
        await using var waitingReader = Database(readerLock);
        var waiting = Source(waitingReader, new SqlSyncCapabilityStateReader(waitingReader), new ValidSession())
            .ReadAsync(actor, [student], default);
        await readerLock.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
        await firstWriter.SaveChangesAsync();
        await firstTransaction.CommitAsync();
        var afterCommit = await waiting;
        Assert.Equal(1, afterCommit[student].RouteProgress.Completed);
        Assert.Equal("green", afterCommit[student].TrackingStatus);
        await using var unknown = Database();
        var unavailable = await Source(unknown, new UnknownGuard(), new ValidSession()).ReadAsync(actor, [student, noRoute], default);
        Assert.Equal("unavailable", unavailable[student].RouteProgress.Status);
        Assert.Equal("no_route", unavailable[noRoute].TrackingStatus);
        Assert.Equal(new CurrentRouteValue("available", "Ruta sintética", versionId, 1), unavailable[student].CurrentRoute);
        await using var denied = Database();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Source(denied, new SqlSyncCapabilityStateReader(denied), new InvalidSession()).ReadAsync(actor, [student], default));
        await using var unverified = Database();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Source(unverified, new SqlSyncCapabilityStateReader(unverified), new FailingSession()).ReadAsync(actor, [student], default));

        await using (var readingDuringTransition = Database())
        {
            var guardGate = new PausingGuard(new SqlSyncCapabilityStateReader(readingDuringTransition));
            var guardedRead = Source(readingDuringTransition, guardGate, new ValidSession()).ReadAsync(actor, [student], default);
            await guardGate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
            var guardWrite = new ObserveGuardWrite();
            await using var transition = Database(guardWrite);
            var changing = transition.SyncCapabilityStates.Where(row => row.Id == 1)
                .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.State, (int)SyncCapabilityState.Unknown));
            try
            {
                await guardWrite.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
                Assert.False(changing.IsCompleted);
            }
            finally { guardGate.Release.TrySetResult(); }
            Assert.Equal("green", (await guardedRead.WaitAsync(TimeSpan.FromSeconds(20)))[student].TrackingStatus);
            Assert.Equal(1, await changing.WaitAsync(TimeSpan.FromSeconds(20)));
        }
        await using (var unknownDatabaseGuard = Database())
        {
            var guarded = await Source(unknownDatabaseGuard, new SqlSyncCapabilityStateReader(unknownDatabaseGuard), new ValidSession())
                .ReadAsync(actor, [student], default);
            Assert.Equal("unavailable", guarded[student].TrackingStatus);
        }
        await using (var transition = Database())
        {
            await transition.SyncCapabilityStates.Where(row => row.Id == 1)
                .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.State, (int)SyncCapabilityState.ClosedWithoutConfirmations));
        }

        await using (var beforeRetirement = Database())
        {
            var retirementGate = new PausingGuard(new SqlSyncCapabilityStateReader(beforeRetirement));
            var readingBeforeRetirement = Source(beforeRetirement, retirementGate, new ValidSession()).ReadAsync(actor, [student], default);
            await retirementGate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
            var retirementLock = new ObserveActorLock();
            await using var retireDb = Database(retirementLock);
            var clock = new SystemClock();
            var auth = new BusinessAuthorizationService(new UserAccountRepository(retireDb), new NoCoverageAuthorizationReader(), new NoopSink(), clock);
            var executor = new SqlActivityRetirementExecutor(retireDb, auth, new TransactionalSecurityEventWriter(retireDb), clock);
            var retiring = executor.ExecuteAsync(new(actor, assignmentId, Guid.NewGuid().ToString("D"), null),
                new(student, BusinessLifecycleState.Active, null, "synthetic"), default);
            try
            {
                await retirementLock.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
                Assert.False(retiring.IsCompleted);
            }
            finally { retirementGate.Release.TrySetResult(); }
            Assert.Equal(1, (await readingBeforeRetirement)[student].RouteProgress.Completed);
            Assert.Equal("retired", (await retiring.WaitAsync(TimeSpan.FromSeconds(20))).Code);
        }
        await using (var afterRetirement = Database())
        {
            var result = await Source(afterRetirement, new SqlSyncCapabilityStateReader(afterRetirement), new ValidSession())
                .ReadAsync(actor, [student], default);
            Assert.Equal(new RouteProgressValue("available", 0, 3, 0), result[student].RouteProgress);
            Assert.Equal("no_results", result[student].TrackingStatus);
        }

        await using (var linkExtra = Database())
        {
            linkExtra.RouteUnitLinks.Add(new RouteUnitLinkRow { Id = Guid.NewGuid(), RouteAssignmentId = routeAssignmentId,
                StudentId = student, RouteVersionId = versionId, ActivityAssignmentId = extraAssignment,
                ActivityId = extraId, TypeId = typeId, RequirementUnitId = requirementId });
            await linkExtra.SaveChangesAsync();
        }
        var pauseRetirement = new PauseSave();
        await using (var retireFirstDb = Database(saveInterceptor: pauseRetirement))
        {
            var clock = new SystemClock();
            var auth = new BusinessAuthorizationService(new UserAccountRepository(retireFirstDb), new NoCoverageAuthorizationReader(), new NoopSink(), clock);
            var executor = new SqlActivityRetirementExecutor(retireFirstDb, auth, new TransactionalSecurityEventWriter(retireFirstDb), clock);
            var retiring = executor.ExecuteAsync(new(actor, extraAssignment, Guid.NewGuid().ToString("D"), null),
                new(student, BusinessLifecycleState.Active, null, "synthetic"), default);
            await pauseRetirement.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
            var readLock = new ObserveActorLock();
            await using var readAfterDb = Database(readLock);
            var readAfter = Source(readAfterDb, new SqlSyncCapabilityStateReader(readAfterDb), new ValidSession())
                .ReadAsync(actor, [student], default);
            try
            {
                await readLock.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
                Assert.False(readAfter.IsCompleted);
            }
            finally { pauseRetirement.Release.TrySetResult(); }
            Assert.Equal("retired", (await retiring.WaitAsync(TimeSpan.FromSeconds(20))).Code);
            var after = (await readAfter.WaitAsync(TimeSpan.FromSeconds(20)))[student];
            Assert.Equal(new RouteProgressValue("available", 0, 3, 0), after.RouteProgress);
            Assert.Equal("no_results", after.TrackingStatus);
        }

        await using (var transition = Database())
        {
            await transition.Accounts.Where(row => row.Id == actor)
                .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Status, UserAccountStatus.Deactivated));
        }
        await using var revoked = Database();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Source(revoked, new SqlSyncCapabilityStateReader(revoked), new ValidSession()).ReadAsync(actor, [student], default));
    }

    private static HubDbContext Database(DbCommandInterceptor? interceptor = null, ISaveChangesInterceptor? saveInterceptor = null)
    {
        var connection = Environment.GetEnvironmentVariable("HUB_RUT06_TEST_CONNECTION")!;
        var builder = new SqlConnectionStringBuilder(connection);
        Assert.Equal("HubRut06Synthetic", builder.InitialCatalog);
        Assert.StartsWith("127.0.0.1,", builder.DataSource, StringComparison.Ordinal);
        var options = new DbContextOptionsBuilder<HubDbContext>().UseSqlServer(connection);
        if (interceptor is not null) options.AddInterceptors(interceptor);
        if (saveInterceptor is not null) options.AddInterceptors(saveInterceptor);
        return new HubDbContext(options.Options);
    }

    private static SqlRouteProgressSource Source(HubDbContext db, ISyncCapabilityStateReader capability,
        IActivityResultSessionValidator sessions)
    {
        var clock = new SystemClock();
        var auth = new BusinessAuthorizationService(new UserAccountRepository(db), new NoCoverageAuthorizationReader(), new NoopSink(), clock);
        return new(db, auth, sessions, capability, new SyncEvidenceReader(db, capability, new SyntheticSafety()));
    }

    private sealed class PausingGuard(ISyncCapabilityStateReader inner) : ISyncCapabilityStateReader
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool paused;
        public async Task<SyncCapabilityState> ReadLockedAsync(CancellationToken cancellationToken)
        {
            var state = await inner.ReadLockedAsync(cancellationToken);
            if (!paused)
            {
                paused = true;
                Entered.TrySetResult();
                await Release.Task.WaitAsync(cancellationToken);
            }
            return state;
        }
    }
    private sealed class ValidSession : IActivityResultSessionValidator
    { public Task<bool> IsValidAsync(Guid actorId, CancellationToken cancellationToken) => Task.FromResult(true); }
    private sealed class InvalidSession : IActivityResultSessionValidator
    { public Task<bool> IsValidAsync(Guid actorId, CancellationToken cancellationToken) => Task.FromResult(false); }
    private sealed class FailingSession : IActivityResultSessionValidator
    { public Task<bool> IsValidAsync(Guid actorId, CancellationToken cancellationToken) => throw new InvalidOperationException("synthetic"); }
    private sealed class SyntheticSafety : IActivitySendSafetyPolicy
    { public bool Enabled => false; public bool HistoryVerified => true; }
    private sealed class UnknownGuard : ISyncCapabilityStateReader
    { public Task<SyncCapabilityState> ReadLockedAsync(CancellationToken cancellationToken) => Task.FromResult(SyncCapabilityState.Unknown); }
    private sealed class ObserveStudentLock : DbCommandInterceptor
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("[STUDENT] WITH (UPDLOCK, HOLDLOCK)", StringComparison.Ordinal)) Entered.TrySetResult();
            return ValueTask.FromResult(result);
        }
    }
    private sealed class ObserveActorLock : DbCommandInterceptor
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("[APP_USER] WITH (UPDLOCK, HOLDLOCK)", StringComparison.Ordinal)) Entered.TrySetResult();
            return ValueTask.FromResult(result);
        }
    }
    private sealed class PauseSave : SaveChangesInterceptor
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Entered.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            return result;
        }
    }
    private sealed class ObserveGuardWrite : DbCommandInterceptor
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("ACTIVITY_SYNC_CAPABILITY", StringComparison.Ordinal)) Entered.TrySetResult();
            return ValueTask.FromResult(result);
        }
    }
    private sealed class NoopSink : ISecurityEventSink
    { public Task WriteAsync(SecurityEvent securityEvent, CancellationToken cancellationToken) => Task.CompletedTask; }
}
