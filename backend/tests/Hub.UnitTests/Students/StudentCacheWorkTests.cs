using Hub.Models.Students;
using Xunit;

namespace Hub.UnitTests.Students;

public sealed class StudentCacheWorkTests
{
    [Fact]
    public void Lease_RejectsOtherHoldersUntilExpiry_AndFencesPreviousGeneration()
    {
        var now = new DateTimeOffset(2026, 12, 28, 0, 0, 0, TimeSpan.Zero);
        var lease = new StudentCacheLease { Resource = "student-crm-cache" };
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        Assert.True(lease.TryAcquire(first, now, TimeSpan.FromMinutes(1)));
        var previousGeneration = lease.Generation;
        Assert.False(lease.TryAcquire(second, now.AddSeconds(59), TimeSpan.FromMinutes(1)));
        Assert.True(lease.TryAcquire(second, now.AddMinutes(1), TimeSpan.FromMinutes(1)));
        Assert.True(lease.Generation > previousGeneration);
        Assert.False(lease.TryRenew(first, previousGeneration, now.AddMinutes(1), TimeSpan.FromMinutes(1)));
        Assert.True(lease.TryRenew(second, lease.Generation, now.AddMinutes(1), TimeSpan.FromMinutes(1)));
    }

    [Fact]
    public void Lease_ExpiredHolderCannotRenewEvenIfNoOtherInstanceAcquiredIt()
    {
        var now = new DateTimeOffset(2026, 12, 28, 0, 0, 0, TimeSpan.Zero);
        var lease = new StudentCacheLease { Resource = "student-crm-cache" };
        var holder = Guid.NewGuid();
        Assert.True(lease.TryAcquire(holder, now, TimeSpan.FromMinutes(1)));
        Assert.False(lease.TryRenew(holder, lease.Generation, now.AddMinutes(1), TimeSpan.FromMinutes(1)));
    }

    [Fact]
    public void LeaseReleaseAllowsAnotherHolderAndKeepsGenerationMonotonic()
    {
        var now = DateTimeOffset.UtcNow;
        var lease = new StudentCacheLease { Resource = "student-crm-cache" };
        var holder = Guid.NewGuid();
        Assert.True(lease.TryAcquire(holder, now, TimeSpan.FromMinutes(1)));
        var generation = lease.Generation;
        Assert.False(lease.TryRelease(Guid.NewGuid(), generation, now));
        Assert.True(lease.TryRelease(holder, generation, now));
        Assert.True(lease.TryAcquire(Guid.NewGuid(), now, TimeSpan.FromMinutes(1)));
        Assert.True(lease.Generation > generation);
    }

    [Fact]
    public void RecoveryRetainsCommittedProgressAndUsesNewLeaseGeneration()
    {
        var now = DateTimeOffset.UtcNow;
        var work = new StudentCacheRefreshRequest(Guid.NewGuid(), "sweep", "all", now);
        Assert.True(work.TryStart(1, now, maxAttempts: 3));
        var lastStudent = Guid.NewGuid();
        work.RecordBatch(1, 0, lastStudent);
        Assert.False(work.TryStart(1, now, maxAttempts: 3));
        Assert.True(work.TryStart(2, now.AddMinutes(1), maxAttempts: 3));
        Assert.Equal(1, work.ProcessedCount);
        Assert.Equal(1, work.SucceededCount);
        Assert.Equal(lastStudent, work.LastProcessedTargetId);
        Assert.Equal(2, work.AttemptCount);
        Assert.Equal(2, work.LeaseGeneration);
    }

    [Fact]
    public void RecoveryExhaustionEndsWorkWithoutClaimingSuccess()
    {
        var now = DateTimeOffset.UtcNow;
        var work = new StudentCacheRefreshRequest(Guid.NewGuid(), "sweep", "all", now);
        Assert.True(work.TryStart(1, now, maxAttempts: 1));
        Assert.False(work.TryStart(2, now.AddMinutes(1), maxAttempts: 1));
        Assert.Equal(StudentCacheWorkState.Failed, work.State);
        Assert.Equal(0, work.ProcessedCount);
        Assert.Equal("retry_exhausted", work.OutcomeCategory);
    }

    [Fact]
    public void InterruptedWork_WithSuccesses_IsNotCompleted()
    {
        var work = new StudentCacheRefreshRequest(Guid.NewGuid(), "student", "local-id", DateTimeOffset.UtcNow);
        work.RecordSuccess();
        work.Finish(allTargetsProcessed: false, hadError: true, DateTimeOffset.UtcNow);
        Assert.Equal(StudentCacheWorkState.Partial, work.State);
        Assert.False(string.IsNullOrWhiteSpace(work.OutcomeCategory));
        Assert.Equal(1, work.ProcessedCount);
        Assert.Equal(1, work.SucceededCount);
        Assert.Equal(0, work.FailedCount);
    }

    [Fact]
    public void EmptySuccessfulWork_IsCompleted()
    {
        var work = new StudentCacheRefreshRequest(Guid.NewGuid(), "sweep", "all", DateTimeOffset.UtcNow);
        work.Finish(allTargetsProcessed: true, hadError: false, DateTimeOffset.UtcNow);
        Assert.Equal(StudentCacheWorkState.Completed, work.State);
    }
}
