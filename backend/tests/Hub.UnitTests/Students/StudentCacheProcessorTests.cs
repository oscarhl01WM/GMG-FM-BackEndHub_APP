using Hub.Business.Students;
using Hub.Models.Students;
using Hub.Api.Students;
using Xunit;

namespace Hub.UnitTests.Students;

public sealed class StudentCacheProcessorTests
{
    [Fact]
    public void HostSettingsRequireEightHoursOrLessAndLeaseRenewalBeforeExpiry()
    {
        Assert.True(new StudentCacheOptions().IsValid());
        Assert.False(new StudentCacheOptions { IntervalHours = 9 }.IsValid());
        Assert.False(new StudentCacheOptions { LeaseSeconds = 30, RenewalSeconds = 30 }.IsValid());
        Assert.False(new StudentCacheOptions { BatchSize = 101 }.IsValid());
        Assert.False(new StudentCacheOptions { RequestSpacingMilliseconds = 0 }.IsValid());
    }
    [Fact]
    public async Task SweepCountsEachStudentOnceAcrossBatches()
    {
        var store = new StudentCacheRefreshEngineTests.Store();
        var source = new StudentCacheRefreshEngineTests.Source();
        var references = Enumerable.Range(0, 101).Select(i => new StudentReference(Guid.NewGuid(), $"deal-{i}", $"contact-{i}")).ToArray();
        var engine = new StudentCacheRefreshEngine(store, source, source, TimeProvider.System, "pipeline");
        var runner = new StudentCacheWorkRunner(store, new Directory(references), engine, source, TimeProvider.System, 100);
        var work = new StudentCacheRefreshRequest(Guid.NewGuid(), "sweep", "all", DateTimeOffset.UtcNow);
        var holder = Guid.NewGuid();
        Assert.True(work.TryStart(1, DateTimeOffset.UtcNow, 3));
        Assert.True(await runner.RunAsync(work, new(holder, 1, DateTimeOffset.UtcNow.AddMinutes(1)), default));
        Assert.Equal(StudentCacheWorkState.Completed, store.Completed!.State);
        Assert.Equal(101, work.ProcessedCount);
        Assert.Equal(101, work.SucceededCount);
    }

    [Fact]
    public async Task CancellationDoesNotMarkInterruptedWorkAsCompleted()
    {
        var store = new StudentCacheRefreshEngineTests.Store();
        var source = new StudentCacheRefreshEngineTests.Source();
        var runner = new StudentCacheWorkRunner(store, new Directory([]),
            new StudentCacheRefreshEngine(store, source, source, TimeProvider.System, "pipeline"), source, TimeProvider.System, 100);
        var work = new StudentCacheRefreshRequest(Guid.NewGuid(), "sweep", "all", DateTimeOffset.UtcNow);
        Assert.True(work.TryStart(1, DateTimeOffset.UtcNow, 3));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunAsync(work, new(Guid.NewGuid(), 1, DateTimeOffset.UtcNow.AddMinutes(1)), cancelled.Token));
        Assert.Null(store.Completed);
    }

    [Fact]
    public async Task TargetedRequestSatisfiedByRecentSweepDoesNotReadCrmAgain()
    {
        var reference = new StudentReference(Guid.NewGuid(), "deal", "contact");
        var now = DateTimeOffset.UtcNow;
        var store = new StudentCacheRefreshEngineTests.Store();
        store.Profiles[reference.Id] = new(reference.Id, 0, "contact")
        { DealState = StudentCacheComponentState.Available, ContactState = StudentCacheComponentState.Available,
          DealFetchedAtUtc = now, ContactFetchedAtUtc = now };
        var source = new StudentCacheRefreshEngineTests.Source();
        var runner = new StudentCacheWorkRunner(store, new Directory([reference]),
            new StudentCacheRefreshEngine(store, source, source, TimeProvider.System, "pipeline"), source, TimeProvider.System, 100);
        var work = new StudentCacheRefreshRequest(Guid.NewGuid(), "student", reference.Id.ToString("D"), now.AddMinutes(-1));
        Assert.True(work.TryStart(1, now, 3));
        Assert.True(await runner.RunAsync(work, new(Guid.NewGuid(), 1, now.AddMinutes(1)), default));
        Assert.Equal(StudentCacheWorkState.Completed, work.State);
        Assert.Empty(source.ContactIds);
    }

    [Fact]
    public async Task RecoveredSweepContinuesAfterLastCommittedTargetWithoutDoubleCounting()
    {
        var now = DateTimeOffset.UtcNow;
        var references = Enumerable.Range(0, 3).Select(i => new StudentReference(Guid.NewGuid(), $"deal-{i}", $"contact-{i}")).ToArray();
        var store = new StudentCacheRefreshEngineTests.Store();
        var source = new StudentCacheRefreshEngineTests.Source();
        var runner = new StudentCacheWorkRunner(store, new Directory(references),
            new StudentCacheRefreshEngine(store, source, source, TimeProvider.System, "pipeline"), source, TimeProvider.System, 100);
        var work = new StudentCacheRefreshRequest(Guid.NewGuid(), "sweep", "all", now);
        Assert.True(work.TryStart(1, now, 3));
        work.RecordBatch(1, 0, references[0].Id);
        Assert.True(work.TryStart(2, now.AddMinutes(1), 3));
        Assert.True(await runner.RunAsync(work, new(Guid.NewGuid(), 2, now.AddMinutes(2)), default));
        Assert.Equal(3, work.ProcessedCount);
        Assert.Equal(3, work.SucceededCount);
        Assert.DoesNotContain("contact-0", source.ContactIds);
        Assert.Equal(2, source.ContactIds.Length);
    }

    internal sealed class Directory(IReadOnlyList<StudentReference> references) : IStudentDirectoryRepository
    {
        public Task<IReadOnlyList<StudentReference>> ListAsync(CancellationToken ct) => Task.FromResult(references);
        public Task<StudentReference?> FindAsync(Guid id, CancellationToken ct) => Task.FromResult(references.FirstOrDefault(x => x.Id == id));
    }
}
