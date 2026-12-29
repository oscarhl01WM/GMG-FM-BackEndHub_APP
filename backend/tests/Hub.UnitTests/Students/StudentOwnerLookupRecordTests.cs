using Hub.Models.Students;
using Xunit;

namespace Hub.UnitTests.Students;

public sealed class StudentOwnerLookupRecordTests
{
    [Fact]
    public void NegativeLookup_IsFreshForEightHours()
    {
        var now = new DateTimeOffset(2026, 12, 28, 10, 0, 0, TimeSpan.Zero);
        var lookup = new StudentCrmOwnerLookupRecord(Guid.NewGuid());
        lookup.RecordSuccess(OwnerLookupOutcome.NotFound, null, now);
        Assert.True(lookup.IsFresh(now.AddHours(7), TimeSpan.FromHours(8)));
        Assert.False(lookup.IsFresh(now.AddHours(8), TimeSpan.FromHours(8)));
    }

    [Fact]
    public void AmbiguousLookupIsFreshButCannotHaveAnOwner()
    {
        var now = DateTimeOffset.UtcNow;
        var lookup = new StudentCrmOwnerLookupRecord(Guid.NewGuid());
        Assert.Throws<ArgumentException>(() => lookup.RecordSuccess(OwnerLookupOutcome.Ambiguous, "owner", now));
        lookup.RecordSuccess(OwnerLookupOutcome.Ambiguous, null, now);
        Assert.True(lookup.IsFresh(now.AddHours(7), TimeSpan.FromHours(8)));
        Assert.Null(lookup.OwnerId);
    }

    [Fact]
    public void Invalidation_RejectsPreviousGeneration()
    {
        var lookup = new StudentCrmOwnerLookupRecord(Guid.NewGuid());
        var generation = lookup.LookupGeneration;
        lookup.Invalidate();
        Assert.False(lookup.TryRecordSuccess(generation, OwnerLookupOutcome.Found, "owner", DateTimeOffset.UtcNow));
    }

    [Fact]
    public void FailureDoesNotErasePriorSuccessOrRenewItsTimestamp()
    {
        var now = new DateTimeOffset(2026, 12, 28, 0, 0, 0, TimeSpan.Zero);
        var lookup = new StudentCrmOwnerLookupRecord(Guid.NewGuid());
        lookup.RecordSuccess(OwnerLookupOutcome.Found, "owner", now);
        lookup.RecordFailure("unavailable", now.AddHours(8), now.AddHours(8).AddMinutes(2));
        Assert.Equal(OwnerLookupOutcome.Found, lookup.Outcome);
        Assert.Equal("owner", lookup.OwnerId);
        Assert.Equal(now, lookup.LookupAtUtc);
        Assert.Equal(now.AddHours(8).AddMinutes(2), lookup.NextRetryAtUtc);
        lookup.RecordSuccess(OwnerLookupOutcome.NotFound, null, now.AddHours(9));
        Assert.Null(lookup.LastFailureAtUtc);
        Assert.Null(lookup.NextRetryAtUtc);
    }

    [Fact]
    public void InvalidationClearsFailureAndRetryForPreviousEmail()
    {
        var now = DateTimeOffset.UtcNow;
        var lookup = new StudentCrmOwnerLookupRecord(Guid.NewGuid());
        lookup.RecordFailure("unavailable", now, now.AddMinutes(2));
        lookup.Invalidate();
        Assert.Null(lookup.LastFailureAtUtc);
        Assert.Null(lookup.FailureCategory);
        Assert.Null(lookup.NextRetryAtUtc);
    }
}
