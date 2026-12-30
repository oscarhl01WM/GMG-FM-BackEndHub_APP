using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Text.Json;
using Hub.Api.Observability;
using Hub.Business.Activities;
using Hub.Business.ActivityResults;
using Hub.Business.RouteAssignments;
using Hub.Models.Activities;
using Hub.Models.ActivityTypes;
using Hub.Models.Enums;
using Hub.Models.Identity;
using Hub.Models.RouteAssignments;
using Hub.Models.Routes;
using Hub.Models.Students;
using Hub.Repositories.Activities;
using Hub.Repositories.ActivityResults;
using Hub.Repositories.Identity;
using Hub.Repositories.Persistence;
using Hub.Repositories.RouteAssignments;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace Hub.UnitTests.RouteAssignments;

public sealed partial class RouteProgressSqlTests
{
    [RouteProgressSqlFact]
    public async Task MeasuresFiftyBusinessesWithLinkedResults()
    {
        var fixtures = new List<ConcurrentFixture>();
        for (var index = 0; index < 50; index++) fixtures.Add(await SeedConcurrentFixture());
        var observer = new CountCommands();
        await using var db = Database(observer);
        var watch = Stopwatch.StartNew();
        var result = await Source(db, new SqlSyncCapabilityStateReader(db), new ValidSession())
            .ReadAsync(fixtures[0].Actor, fixtures.Select(x => x.Student).ToArray(), default);
        watch.Stop();
        Assert.Equal(50, result.Count);
        Assert.All(result.Values, value => Assert.Equal(new RouteProgressValue("available", 1, 1, 100), value.RouteProgress));
        Assert.Equal(50, observer.StudentLocks);
        Console.WriteLine($"RUT06 synthetic batch: students=50, linked results=50, commands={observer.Commands}, student locks={observer.StudentLocks}, elapsed_ms={watch.ElapsedMilliseconds}");
    }

    [RouteProgressSqlFact]
    public async Task UnlinkAndReadSerializeInBothOrders()
    {
        var first = await SeedConcurrentFixture();
        var firstVersion = await RouteRevision(first.RouteAssignment);
        await using (var reader = Database())
        {
            var gate = new PausingGuard(new SqlSyncCapabilityStateReader(reader));
            var reading = Source(reader, gate, new ValidSession()).ReadAsync(first.Actor, [first.Student], default);
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
            var observer = new ObserveStudentLock();
            await using var writer = Database(observer);
            await using var transaction = await writer.Database.BeginTransactionAsync(IsolationLevel.Serializable);
            var unlink = Manual(writer).StageAsync(new(first.Actor, first.RouteAssignment, first.Unit, firstVersion, null), first.Student, default);
            try
            {
                await observer.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
                Assert.False(unlink.IsCompleted);
            }
            finally { gate.Release.TrySetResult(); }
            Assert.Equal(1, (await reading.WaitAsync(TimeSpan.FromSeconds(20)))[first.Student].RouteProgress.Completed);
            await unlink.WaitAsync(TimeSpan.FromSeconds(20));
            await writer.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        Assert.Equal(0, (await ReadFixture(first)).RouteProgress.Completed);

        var second = await SeedConcurrentFixture();
        var secondVersion = await RouteRevision(second.RouteAssignment);
        await using (var writer = Database())
        await using (var transaction = await writer.Database.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            await Manual(writer).StageAsync(new(second.Actor, second.RouteAssignment, second.Unit, secondVersion, null), second.Student, default);
            await writer.SaveChangesAsync();
            var observer = new ObserveStudentLock();
            await using var reader = Database(observer);
            var reading = Source(reader, new SqlSyncCapabilityStateReader(reader), new ValidSession()).ReadAsync(second.Actor, [second.Student], default);
            await observer.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.False(reading.IsCompleted);
            await transaction.CommitAsync();
            var summary = (await reading.WaitAsync(TimeSpan.FromSeconds(20)))[second.Student];
            Assert.Equal(new RouteProgressValue("available", 0, 1, 0), summary.RouteProgress);
            Assert.Equal("no_results", summary.TrackingStatus);
        }
    }

    [RouteProgressSqlFact]
    public async Task RouteReplacementAndReadSerializeInBothOrders()
    {
        var first = await SeedConcurrentFixture();
        var firstWrite = await Replacement(first);
        await using (var reader = Database())
        {
            var gate = new PausingGuard(new SqlSyncCapabilityStateReader(reader));
            var reading = Source(reader, gate, new ValidSession()).ReadAsync(first.Actor, [first.Student], default);
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
            var observer = new ObserveStudentLock();
            await using var writer = Database(observer);
            await using var transaction = await writer.Database.BeginTransactionAsync(IsolationLevel.Serializable);
            var replacing = new RouteAssignmentRepository(writer, new SqlRouteVersionLock(writer)).StageAsync(firstWrite, default);
            try
            {
                await observer.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
                Assert.False(replacing.IsCompleted);
            }
            finally { gate.Release.TrySetResult(); }
            var before = (await reading.WaitAsync(TimeSpan.FromSeconds(20)))[first.Student];
            Assert.Equal(new RouteProgressValue("available", 1, 1, 100), before.RouteProgress);
            Assert.Equal(new CurrentRouteValue("available", "Ruta sintética", first.Version, 1), before.CurrentRoute);
            await replacing.WaitAsync(TimeSpan.FromSeconds(20));
            await writer.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        var afterReplacement = await ReadFixture(first);
        Assert.Equal(new RouteProgressValue("available", 1, 2, 50), afterReplacement.RouteProgress);
        Assert.Equal(new CurrentRouteValue("available", "Ruta sintética dos", firstWrite.Route.RouteVersionId, 2), afterReplacement.CurrentRoute);

        var second = await SeedConcurrentFixture();
        var secondWrite = await Replacement(second);
        await using (var writer = Database())
        await using (var transaction = await writer.Database.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            await new RouteAssignmentRepository(writer, new SqlRouteVersionLock(writer)).StageAsync(secondWrite, default);
            await writer.SaveChangesAsync();
            var observer = new ObserveStudentLock();
            await using var reader = Database(observer);
            var reading = Source(reader, new SqlSyncCapabilityStateReader(reader), new ValidSession()).ReadAsync(second.Actor, [second.Student], default);
            await observer.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.False(reading.IsCompleted);
            await transaction.CommitAsync();
            var after = (await reading.WaitAsync(TimeSpan.FromSeconds(20)))[second.Student];
            Assert.Equal(new RouteProgressValue("available", 1, 2, 50), after.RouteProgress);
            Assert.Equal(new CurrentRouteValue("available", "Ruta sintética dos", secondWrite.Route.RouteVersionId, 2), after.CurrentRoute);
        }
    }

    [RouteProgressSqlFact]
    public async Task RevokedRealSessionAndAccountAreRevalidatedUnderLock()
    {
        var fixture = await SeedConcurrentFixture();
        var sessionId = Guid.NewGuid();
        await using (var seed = Database())
        {
            var now = DateTimeOffset.UtcNow;
            seed.Sessions.Add(new UserSession { Id = sessionId, UserId = fixture.Actor, CreatedAtUtc = now,
                ExpiresAtUtc = now.AddHours(1) });
            await seed.SaveChangesAsync();
        }
        await using (var revoking = Database())
        await using (var transaction = await revoking.Database.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            await revoking.Sessions.Where(x => x.Id == sessionId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAtUtc, DateTimeOffset.UtcNow));
            var observer = new ObserveSessionLock();
            await using var reader = Database(observer);
            var validator = new SqlActivityResultSessionValidator(reader, new SessionContext(sessionId), new SystemClock());
            var reading = Source(reader, new SqlSyncCapabilityStateReader(reader), validator).ReadAsync(fixture.Actor, [fixture.Student], default);
            await observer.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.False(reading.IsCompleted);
            await transaction.CommitAsync();
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => reading.WaitAsync(TimeSpan.FromSeconds(20)));
        }
        var another = await SeedConcurrentFixture();
        await using (var revoking = Database())
        await using (var transaction = await revoking.Database.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            await revoking.Accounts.Where(x => x.Id == another.Actor)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, UserAccountStatus.Deactivated));
            var observer = new ObserveActorLock();
            await using var reader = Database(observer);
            var reading = Source(reader, new SqlSyncCapabilityStateReader(reader), new ValidSession()).ReadAsync(another.Actor, [another.Student], default);
            await observer.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.False(reading.IsCompleted);
            await transaction.CommitAsync();
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => reading.WaitAsync(TimeSpan.FromSeconds(20)));
        }
    }

    [RouteProgressSqlFact]
    public async Task ReadFinishesBeforeConcurrentSessionOrAccountRevocation()
    {
        var sessionFixture = await SeedConcurrentFixture();
        var sessionId = Guid.NewGuid();
        await using (var seed = Database())
        {
            var now = DateTimeOffset.UtcNow;
            seed.Sessions.Add(new UserSession { Id = sessionId, UserId = sessionFixture.Actor,
                CreatedAtUtc = now, ExpiresAtUtc = now.AddHours(1) });
            await seed.SaveChangesAsync();
        }
        await using (var reader = Database())
        {
            var gate = new PausingGuard(new SqlSyncCapabilityStateReader(reader));
            var session = new SqlActivityResultSessionValidator(reader, new SessionContext(sessionId), new SystemClock());
            var reading = Source(reader, gate, session).ReadAsync(sessionFixture.Actor, [sessionFixture.Student], default);
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
            var observer = new ObserveRevocationWrite("USER_SESSION");
            await using var revoking = Database(observer);
            var revoke = revoking.Sessions.Where(x => x.Id == sessionId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAtUtc, DateTimeOffset.UtcNow));
            try
            {
                await observer.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
                Assert.False(revoke.IsCompleted);
            }
            finally { gate.Release.TrySetResult(); }
            Assert.Equal("green", (await reading.WaitAsync(TimeSpan.FromSeconds(20)))[sessionFixture.Student].TrackingStatus);
            Assert.Equal(1, await revoke.WaitAsync(TimeSpan.FromSeconds(20)));
        }
        await using (var denied = Database())
        {
            var session = new SqlActivityResultSessionValidator(denied, new SessionContext(sessionId), new SystemClock());
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                Source(denied, new SqlSyncCapabilityStateReader(denied), session).ReadAsync(sessionFixture.Actor, [sessionFixture.Student], default));
        }

        var accountFixture = await SeedConcurrentFixture();
        await using (var reader = Database())
        {
            var gate = new PausingGuard(new SqlSyncCapabilityStateReader(reader));
            var reading = Source(reader, gate, new ValidSession()).ReadAsync(accountFixture.Actor, [accountFixture.Student], default);
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
            var observer = new ObserveRevocationWrite("APP_USER");
            await using var revoking = Database(observer);
            var revoke = revoking.Accounts.Where(x => x.Id == accountFixture.Actor)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, UserAccountStatus.Deactivated));
            try
            {
                await observer.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
                Assert.False(revoke.IsCompleted);
            }
            finally { gate.Release.TrySetResult(); }
            Assert.Equal("green", (await reading.WaitAsync(TimeSpan.FromSeconds(20)))[accountFixture.Student].TrackingStatus);
            Assert.Equal(1, await revoke.WaitAsync(TimeSpan.FromSeconds(20)));
        }
        await using var deniedAccount = Database();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Source(deniedAccount,
            new SqlSyncCapabilityStateReader(deniedAccount), new ValidSession()).ReadAsync(accountFixture.Actor, [accountFixture.Student], default));
    }

    private static async Task<ConcurrentFixture> SeedConcurrentFixture()
    {
        var f = new ConcurrentFixture(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var now = DateTimeOffset.UtcNow;
        var criterion = Json(new[] { new ActivityCriterion("attendance", null) });
        var template = Json(new ActivityTemplateView(1, [], [], []));
        await using var db = Database();
        var guard = await db.SyncCapabilityStates.SingleAsync(row => row.Id == 1);
        guard.State = (int)SyncCapabilityState.ClosedWithoutConfirmations;
        db.Accounts.Add(new UserAccount { Id = f.Actor, Email = $"{f.Actor:N}@example.invalid", Role = UserRole.SuperAdmin,
            Status = UserAccountStatus.Active, PasswordHash = "synthetic", CreatedAtUtc = now });
        db.Students.Add(new StudentRecord(f.Student, $"deal-{f.Student:N}", $"contact-{f.Student:N}"));
        db.ActivityTypes.Add(new ActivityType(f.Type, $"type-{f.Type:N}", $"type-{f.Type:N}", "text"));
        db.CatalogActivities.Add(new CatalogActivity(f.Activity, f.Type, $"activity-{f.Activity:N}", "Actividad", true, "[]", criterion, f.Actor, now));
        db.Routes.Add(new Route(f.Route, f.Actor, now));
        db.RouteVersions.Add(new RouteVersion(f.Version, f.Route, 1, "Ruta sintética", true, null, f.Actor, now));
        db.RouteVersionActivities.Add(new RouteVersionActivity(f.Unit, f.Version, f.Activity, 1));
        db.RouteAssignments.Add(new RouteAssignmentRow { Id = f.RouteAssignment, StudentId = f.Student,
            RouteVersionId = f.Version, CreatedByUserId = f.Actor, CreatedAtUtc = now });
        db.ActivityAssignments.Add(new ActivityAssignmentRow { Id = f.Assignment, StudentId = f.Student,
            ActivityId = f.Activity, TypeId = f.Type, AssignedByUserId = f.Actor, AssignedAtUtc = now,
            CriterionSnapshot = criterion, TemplateSnapshot = template });
        db.RouteUnitLinks.Add(new RouteUnitLinkRow { Id = Guid.NewGuid(), RouteAssignmentId = f.RouteAssignment,
            StudentId = f.Student, RouteVersionId = f.Version, ActivityAssignmentId = f.Assignment,
            ActivityId = f.Activity, TypeId = f.Type, ConcreteUnitId = f.Unit });
        db.ActivityResults.Add(new ActivityResultRow { Id = Guid.NewGuid(), AssignmentId = f.Assignment,
            Version = Guid.NewGuid(), Values = Json(new ActivityResultValues(JsonSerializer.SerializeToElement(true), [], [])), CriterionState = "passed" });
        await db.SaveChangesAsync();
        return f;
    }

    private static async Task<RouteAssignmentWriteSet> Replacement(ConcurrentFixture f)
    {
        await using var db = Database();
        var catalog = await db.CatalogActivities.AsNoTracking().SingleAsync(x => x.Id == f.Activity);
        var version = new RouteVersion(Guid.NewGuid(), f.Route, 2, "Ruta sintética dos", true, f.Version, f.Actor, DateTimeOffset.UtcNow);
        var unit = new RouteVersionActivity(Guid.NewGuid(), version.Id, f.Activity, 1);
        db.RouteVersions.Add(version);
        db.RouteVersionActivities.Add(unit);
        db.RouteVersionRequirements.Add(new RouteVersionRequirement(Guid.NewGuid(), version.Id, f.Type, 1));
        await db.SaveChangesAsync();
        var route = new RouteAssignment(Guid.NewGuid(), f.Student, version.Id, f.Actor, DateTimeOffset.UtcNow);
        return new(route, Convert.ToBase64String(version.Version), f.RouteAssignment, [],
            [new RouteUnitLink(route.Id, unit.Id, RouteLinkKind.Activity, f.Assignment)], [],
            new Dictionary<Guid, string> { [f.Activity] = Convert.ToBase64String(catalog.Version) });
    }

    private static ManualRouteLinkRepository Manual(HubDbContext db)
    {
        var clock = new SystemClock();
        return new(db, clock, new TransactionalSecurityEventWriter(db), new ActivityCatalogRepository(db, clock), new ActivityAssignmentSnapshotFactory());
    }
    private static async Task<string> RouteRevision(Guid routeId)
    {
        await using var db = Database();
        return Convert.ToBase64String((await db.RouteAssignments.AsNoTracking().SingleAsync(x => x.Id == routeId)).Version);
    }
    private static async Task<RouteProgressSummary> ReadFixture(ConcurrentFixture f)
    {
        await using var db = Database();
        return (await Source(db, new SqlSyncCapabilityStateReader(db), new ValidSession()).ReadAsync(f.Actor, [f.Student], default))[f.Student];
    }
    private sealed record ConcurrentFixture(Guid Actor, Guid Student, Guid Type, Guid Activity, Guid Route,
        Guid Version, Guid RouteAssignment, Guid Unit, Guid Assignment);
    private sealed record SessionContext(Guid? SessionId) : IResultSessionContext;
    private sealed class ObserveSessionLock : DbCommandInterceptor
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("[USER_SESSION] WITH (UPDLOCK, HOLDLOCK)", StringComparison.Ordinal)) Entered.TrySetResult();
            return ValueTask.FromResult(result);
        }
    }
    private sealed class CountCommands : DbCommandInterceptor
    {
        public int Commands { get; private set; }
        public int StudentLocks { get; private set; }
        private void Count(DbCommand command)
        {
            Commands++;
            if (command.CommandText.Contains("[STUDENT] WITH (UPDLOCK, HOLDLOCK)", StringComparison.Ordinal)) StudentLocks++;
        }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        { Count(command); return ValueTask.FromResult(result); }
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        { Count(command); return ValueTask.FromResult(result); }
        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
        { Count(command); return ValueTask.FromResult(result); }
    }
    private sealed class ObserveRevocationWrite(string table) : DbCommandInterceptor
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains(table, StringComparison.Ordinal)) Entered.TrySetResult();
            return ValueTask.FromResult(result);
        }
    }
}
