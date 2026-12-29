using System.Data;
using Hub.Business.Students;
using Hub.Api.Students;
using Hub.Models.Students;
using Hub.Repositories.Persistence;
using Hub.Repositories.Students;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Collections.Concurrent;
using Xunit;

namespace Hub.UnitTests.Students;

public sealed class StudentRepositoryTests
{
    [IsolatedCacheSqlFact]
    public async Task ContactChangesAndLeaseGenerationRejectLatePublicationsOnSqlServer()
    {
        var connection = Environment.GetEnvironmentVariable("HUB_CACHE_TEST_CONNECTION")!;
        var builder = new SqlConnectionStringBuilder(connection);
        Assert.Matches("^HubCacheTest_[0-9a-f]{32}$", builder.InitialCatalog);
        await using var db = new HubDbContext(new DbContextOptionsBuilder<HubDbContext>().UseSqlServer(connection).Options);
        var students = new StudentRepository(db);
        var cache = new StudentCacheRepository(db);
        var deal = $"synthetic-{Guid.NewGuid():N}";
        Assert.Equal(StudentSyncOutcome.Created, await students.SynchronizeAsync(new StudentIdentity(deal, "contact-a"), default));
        var student = await db.Students.AsNoTracking().SingleAsync(item => item.HubspotDealId == deal);
        var old = new StudentCrmCacheRecord(student.Id, student.AssociationGeneration, "contact-a");
        Assert.Equal(StudentSyncOutcome.Unchanged, await students.SynchronizeAsync(new StudentIdentity(deal, "contact-a"), default));
        var holder = Guid.NewGuid();
        var lease = await cache.AcquireLeaseAsync(holder, TimeSpan.FromMinutes(2), default);
        Assert.NotNull(lease);
        await db.Database.OpenConnectionAsync();
        var scheduled = await cache.ScheduleDueAsync(holder, lease!.Generation, 8, 50, default);
        Assert.Contains(scheduled, new[] { StudentCacheScheduleResult.Enqueued, StudentCacheScheduleResult.NotDue, StudentCacheScheduleResult.Coalesced });
        var nextScheduled = await db.StudentCacheSchedules.AsNoTracking().Where(item => item.Resource == StudentCacheRepository.LeaseResource)
            .Select(item => item.NextScheduledAtUtc).SingleAsync();
        var futureWork = new StudentCacheRefreshRequest(Guid.NewGuid(), "student", student.Id.ToString("D"), DateTimeOffset.UtcNow.AddHours(1));
        futureWork.Finish(allTargetsProcessed: true, hadError: false, DateTimeOffset.UtcNow.AddHours(1));
        db.StudentCacheRefreshRequests.Add(futureWork);
        await db.SaveChangesAsync();
        db.Entry(futureWork).State = EntityState.Detached;
        Assert.True(await cache.EnqueueAsync("student", student.Id.ToString("D"), 50, DateTimeOffset.UtcNow, default));
        Assert.True(await cache.EnqueueAsync("student", student.Id.ToString("D"), 1, DateTimeOffset.UtcNow, default));
        var activeCount = await db.StudentCacheRefreshRequests.CountAsync(item =>
            item.State == StudentCacheWorkState.Pending || item.State == StudentCacheWorkState.Running);
        Assert.False(await cache.EnqueueAsync("student", Guid.NewGuid().ToString("D"), activeCount, DateTimeOffset.UtcNow, default));
        var latest = await cache.ReadLatestWorkAsync("student", [student.Id.ToString("D")], default);
        Assert.Equal(StudentCacheWorkState.Pending, latest[student.Id.ToString("D")].State);
        Assert.Equal(nextScheduled, await db.StudentCacheSchedules.AsNoTracking().Where(item => item.Resource == StudentCacheRepository.LeaseResource)
            .Select(item => item.NextScheduledAtUtc).SingleAsync());
        Assert.Equal(StudentSyncOutcome.ContactUpdated, await students.SynchronizeAsync(new StudentIdentity(deal, "contact-b"), default));
        Assert.Equal(StudentSyncOutcome.ContactUpdated, await students.SynchronizeAsync(new StudentIdentity(deal, "contact-a"), default));
        var current = await db.Students.AsNoTracking().SingleAsync(item => item.Id == student.Id);
        Assert.Equal(student.AssociationGeneration + 2, current.AssociationGeneration);
        Assert.False(await cache.PublishProfileAsync(old, holder, lease.Generation, default));
        // Simula la pérdida de la conexión del titular antes de que otro proceso tome el lease.
        await db.Database.CloseConnectionAsync();
        await db.StudentCacheLeases.Where(item => item.Resource == StudentCacheRepository.LeaseResource)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.ExpiresAtUtc, DateTimeOffset.UtcNow.AddMinutes(-1)));
        var newHolder = Guid.NewGuid();
        var replacement = await cache.AcquireLeaseAsync(newHolder, TimeSpan.FromMinutes(2), default);
        Assert.NotNull(replacement);
        var fresh = new StudentCrmCacheRecord(current.Id, current.AssociationGeneration, current.HubspotContactId);
        Assert.False(await cache.PublishProfileAsync(fresh, holder, lease.Generation, default));
        Assert.True(await cache.PublishProfileAsync(fresh, newHolder, replacement!.Generation, default));

        var extraDeal = $"synthetic-{Guid.NewGuid():N}";
        Assert.Equal(StudentSyncOutcome.Created, await students.SynchronizeAsync(new StudentIdentity(extraDeal, "contact-extra"), default));
        var extra = await db.Students.AsNoTracking().SingleAsync(item => item.HubspotDealId == extraDeal);
        var batchWork = new StudentCacheRefreshRequest(Guid.NewGuid(), "sweep", $"synthetic-{Guid.NewGuid():N}", DateTimeOffset.UnixEpoch);
        Assert.True(batchWork.TryStart(replacement.Generation, DateTimeOffset.UtcNow, 3));
        db.StudentCacheRefreshRequests.Add(batchWork);
        await db.SaveChangesAsync();
        db.Entry(batchWork).State = EntityState.Detached;
        fresh.DealState = StudentCacheComponentState.Available;
        fresh.ContactState = StudentCacheComponentState.Available;
        fresh.DealFetchedAtUtc = fresh.ContactFetchedAtUtc = DateTimeOffset.UtcNow;
        var savedBatch = await cache.PublishWorkBatchAsync(batchWork.Id, [new(fresh, true)], newHolder, replacement.Generation, default);
        Assert.NotNull(savedBatch);
        Assert.Equal(1, savedBatch!.Succeeded);
        var progress = await db.StudentCacheRefreshRequests.AsNoTracking().SingleAsync(item => item.Id == batchWork.Id);
        Assert.Equal(1, progress.ProcessedCount);
        Assert.Equal(current.Id, progress.LastProcessedTargetId);
        await db.StudentCacheLeases.Where(item => item.Resource == StudentCacheRepository.LeaseResource)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.ExpiresAtUtc, DateTimeOffset.UtcNow.AddMinutes(-1)));
        var recoveredHolder = Guid.NewGuid();
        var recoveredLease = await cache.AcquireLeaseAsync(recoveredHolder, TimeSpan.FromMinutes(2), default);
        Assert.NotNull(recoveredLease);
        var recoveredWork = await cache.ClaimWorkAsync(recoveredHolder, recoveredLease!.Generation, 3, default);
        Assert.Equal(batchWork.Id, recoveredWork!.Id);
        Assert.Equal(1, recoveredWork.ProcessedCount);
        var source = new StudentCacheRefreshEngineTests.Source();
        var references = new[] { new StudentReference(current.Id, current.HubspotDealId, current.HubspotContactId, current.AssociationGeneration),
            new StudentReference(extra.Id, extra.HubspotDealId, extra.HubspotContactId, extra.AssociationGeneration) };
        var engine = new StudentCacheRefreshEngine(cache, source, source, TimeProvider.System, "pipeline");
        var runner = new StudentCacheWorkRunner(cache, new StudentCacheProcessorTests.Directory(references), engine, source, TimeProvider.System, 100);
        Assert.True(await runner.RunAsync(recoveredWork, recoveredLease, default));
        Assert.Equal(2, recoveredWork.ProcessedCount);
        Assert.Equal(2, recoveredWork.SucceededCount);
        Assert.Equal(["contact-extra"], source.ContactIds);

        var accountId = Guid.NewGuid();
        db.Accounts.Add(new Hub.Models.Identity.UserAccount
        {
            Id = accountId, Email = $"{Guid.NewGuid():N}@example.test", PasswordHash = "synthetic",
            Role = Hub.Models.Enums.UserRole.Coordination, Status = Hub.Models.Enums.UserAccountStatus.Active,
            CreatedAtUtc = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
        var ownerTarget = await cache.FindOwnerLookupTargetAsync(accountId, default);
        Assert.NotNull(ownerTarget);
        var ownerWork = new StudentCacheRefreshRequest(Guid.NewGuid(), "owner-lookup", accountId.ToString("D"), DateTimeOffset.UtcNow);
        Assert.True(ownerWork.TryStart(recoveredLease.Generation, DateTimeOffset.UtcNow, 3));
        db.StudentCacheRefreshRequests.Add(ownerWork);
        await db.SaveChangesAsync();
        db.Entry(ownerWork).State = EntityState.Detached;
        var ownerResult = new StudentCrmOwnerLookupResult(OwnerLookupOutcome.Found,
            new StudentCrmOwnerProjection($"owner-{Guid.NewGuid():N}", "Synthetic", ownerTarget!.Email, true));
        Assert.True(await cache.PublishOwnerLookupAsync(ownerTarget, ownerResult, recoveredHolder, recoveredLease.Generation, default, ownerWork.Id));
        Assert.True(await cache.PublishOwnerLookupAsync(ownerTarget, ownerResult, recoveredHolder, recoveredLease.Generation, default, ownerWork.Id));
        var ownerProgress = await db.StudentCacheRefreshRequests.AsNoTracking().SingleAsync(item => item.Id == ownerWork.Id);
        Assert.Equal(1, ownerProgress.ProcessedCount);
        Assert.Equal(accountId, ownerProgress.LastProcessedTargetId);
        ownerProgress.Finish(allTargetsProcessed: true, hadError: false, DateTimeOffset.UtcNow);
        Assert.True(await cache.CompleteWorkAsync(ownerProgress, recoveredHolder, recoveredLease.Generation, default));
        Assert.Equal(1, ownerProgress.SucceededCount);
        foreach (var outcome in new[] { OwnerLookupOutcome.NotFound, OwnerLookupOutcome.Ambiguous })
        {
            var negativeWork = new StudentCacheRefreshRequest(Guid.NewGuid(), "owner-lookup", accountId.ToString("D"), DateTimeOffset.UtcNow);
            Assert.True(negativeWork.TryStart(recoveredLease.Generation, DateTimeOffset.UtcNow, 3));
            db.StudentCacheRefreshRequests.Add(negativeWork);
            await db.SaveChangesAsync();
            db.Entry(negativeWork).State = EntityState.Detached;
            var negativeRunner = new StudentCacheWorkRunner(cache, new StudentCacheProcessorTests.Directory([]), engine,
                new OwnerLookupSource(outcome), TimeProvider.System, 100);
            Assert.True(await negativeRunner.RunAsync(negativeWork, recoveredLease, default));
            Assert.Equal(StudentCacheWorkState.Completed, negativeWork.State);
            Assert.Equal(1, negativeWork.SucceededCount);
            Assert.Equal(0, negativeWork.FailedCount);
            Assert.Null(negativeWork.OutcomeCategory);
            Assert.Equal(outcome, (await db.StudentCrmOwnerLookups.AsNoTracking().SingleAsync(item => item.AccountId == accountId)).Outcome);
        }
        Assert.True(await cache.ReleaseLeaseAsync(recoveredHolder, recoveredLease.Generation, default));
    }

    private sealed class OwnerLookupSource(OwnerLookupOutcome outcome) : IStudentCrmOwnerReader
    {
        public Task<StudentCrmOwnerLookupResult> FindCacheOwnerByEmailAsync(string email, CancellationToken cancellationToken) =>
            Task.FromResult(new StudentCrmOwnerLookupResult(outcome, null));

        public Task<StudentCrmOwnerProjection?> FindCacheOwnerByIdAsync(string ownerId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    [IsolatedCacheSqlFact]
    public async Task ApiHostedProcessorRefreshesSyntheticStudentWithoutWorker()
    {
        var connection = Environment.GetEnvironmentVariable("HUB_CACHE_TEST_CONNECTION")!;
        Assert.Matches("^HubCacheTest_[0-9a-f]{32}$", new SqlConnectionStringBuilder(connection).InitialCatalog);
        var source = new StudentCacheRefreshEngineTests.Source();
        var options = new StudentCacheOptions { PollSeconds = 1, LeaseSeconds = 30, RenewalSeconds = 5, DirectReadTimeoutSeconds = 10 };
        var logs = new ProcessorLogProvider();
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.AddProvider(logs).SetMinimumLevel(LogLevel.Information));
        services.AddSingleton<TimeProvider>(TimeProvider.System);
        services.AddSingleton(Options.Create(options));
        services.AddSingleton(new StudentCrmRateLimiter(TimeProvider.System, TimeSpan.FromMilliseconds(1)));
        services.AddDbContext<HubDbContext>(builder => builder.UseSqlServer(connection));
        services.AddScoped<IStudentCacheRepository, StudentCacheRepository>();
        services.AddScoped<IStudentDirectoryRepository, StudentRepository>();
        services.AddSingleton<IStudentCrmBatchReader>(source);
        services.AddSingleton<IStudentCrmOwnerReader>(source);
        services.AddScoped(provider => new StudentCacheRefreshEngine(provider.GetRequiredService<IStudentCacheRepository>(), source, source, TimeProvider.System, "pipeline"));
        services.AddScoped(provider => new StudentCacheWorkRunner(provider.GetRequiredService<IStudentCacheRepository>(),
            provider.GetRequiredService<IStudentDirectoryRepository>(), provider.GetRequiredService<StudentCacheRefreshEngine>(), source, TimeProvider.System, 100));
        services.AddSingleton<StudentCacheProcessor>();
        await using var provider = services.BuildServiceProvider();
        Guid studentId;
        await using (var seed = provider.CreateAsyncScope())
        {
            var identity = new StudentIdentity($"hosted-{Guid.NewGuid():N}", $"contact-{Guid.NewGuid():N}");
            var repository = seed.ServiceProvider.GetRequiredService<IStudentDirectoryRepository>() as StudentRepository;
            Assert.NotNull(repository);
            Assert.Equal(StudentSyncOutcome.Created, await repository.SynchronizeAsync(identity, default));
            studentId = (await seed.ServiceProvider.GetRequiredService<HubDbContext>().Students.AsNoTracking()
                .SingleAsync(item => item.HubspotDealId == identity.HubspotDealId)).Id;
        }
        var processor = provider.GetRequiredService<StudentCacheProcessor>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        await processor.StartAsync(timeout.Token);
        try
        {
            StudentCrmCacheRecord? profile = null;
            while (profile is null && !timeout.IsCancellationRequested)
            {
                await Task.Delay(100, timeout.Token);
                await using var check = provider.CreateAsyncScope();
                profile = await check.ServiceProvider.GetRequiredService<HubDbContext>().StudentCrmCache.AsNoTracking()
                    .SingleOrDefaultAsync(item => item.StudentId == studentId && item.ContactState == StudentCacheComponentState.Available, timeout.Token);
            }
            Assert.NotNull(profile);
            Assert.Equal("Nombre", profile!.FirstName);
            Assert.True(source.ContactReadCalls >= 1);
            while (!logs.Messages.Any(message => message.Contains("terminada", StringComparison.Ordinal)) && !timeout.IsCancellationRequested)
                await Task.Delay(100, timeout.Token);
            Assert.Contains(logs.Messages, message => message.Contains("Inicio de actualización", StringComparison.Ordinal));
            Assert.Contains(logs.Messages, message => message.Contains("procesados", StringComparison.Ordinal));
            Assert.DoesNotContain(logs.Messages, message => message.Contains("Nombre", StringComparison.Ordinal) ||
                message.Contains("contact-", StringComparison.Ordinal) || message.Contains("hosted-", StringComparison.Ordinal));
        }
        finally
        {
            await processor.StopAsync(CancellationToken.None);
            await using var cleanup = provider.CreateAsyncScope();
            await cleanup.ServiceProvider.GetRequiredService<HubDbContext>().StudentCacheLeases
                .Where(item => item.Resource == StudentCacheRepository.LeaseResource)
                .ExecuteUpdateAsync(update => update.SetProperty(item => item.HolderId, (Guid?)null)
                    .SetProperty(item => item.ExpiresAtUtc, DateTimeOffset.UtcNow.AddMinutes(-1)));
        }
    }
    [Fact]
    public void AssociationGeneration_IsPersistedAsRequiredLong()
    {
        using var db = CreateContext();
        var property = db.Model.FindEntityType(typeof(StudentRecord))!
            .FindProperty(nameof(StudentRecord.AssociationGeneration));
        Assert.NotNull(property);
        Assert.Equal(typeof(long), property!.ClrType);
        Assert.False(property.IsNullable);
    }

    [Fact]
    public async Task ExternalIdsTooLong_FailWithoutOpeningConnection()
    {
        using var db = CreateContext();
        var repository = new StudentRepository(db);
        var longId = new string('x', 451);
        Assert.Equal(StudentSyncOutcome.Failed, await repository.SynchronizeAsync(new StudentIdentity(longId, "contact"), default));
        Assert.Equal(StudentSyncOutcome.Failed, await repository.SynchronizeAsync(new StudentIdentity("deal", longId), default));
        Assert.Equal(ConnectionState.Closed, db.Database.GetDbConnection().State);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task InvalidStudentId_DoesNotOpenConnection(string? id)
    {
        using var db = CreateContext();
        Assert.Null(await new StudentRepository(db).FindByStudentIdAsync(id!, default));
        Assert.Equal(ConnectionState.Closed, db.Database.GetDbConnection().State);
    }

    [Fact]
    public async Task SyncLockCheck_RequiresAnActiveTransaction()
    {
        using var db = CreateContext();
        await Assert.ThrowsAsync<InvalidOperationException>(() => SqlStudentSyncLock.EnsureHeldAsync(db, default));
        Assert.Equal(ConnectionState.Closed, db.Database.GetDbConnection().State);
    }

    private static HubDbContext CreateContext() => new(new DbContextOptionsBuilder<HubDbContext>()
        .UseSqlServer("Server=localhost;Database=design;Integrated Security=true;TrustServerCertificate=true").Options);
}

internal sealed class ProcessorLogProvider : ILoggerProvider
{
    public ConcurrentQueue<string> Messages { get; } = new();
    public ILogger CreateLogger(string categoryName) => categoryName == typeof(StudentCacheProcessor).FullName
        ? new ProcessorLogger(Messages) : NullLogger.Instance;
    public void Dispose() { }

    private sealed class ProcessorLogger(ConcurrentQueue<string> messages) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => messages.Enqueue(formatter(state, exception));
    }
}

public sealed class IsolatedCacheSqlFactAttribute : FactAttribute
{
    public IsolatedCacheSqlFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("HUB_CACHE_TEST_CONNECTION")))
            Skip = "Requiere una base SQL temporal aislada HubCacheTest_<guid>.";
    }
}
