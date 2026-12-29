using Hub.Business.Students;
using Hub.Models.Students;
using Xunit;

namespace Hub.UnitTests.Students;

public sealed class StudentCacheFailureTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void NormalRefresh_DoesNotWarnAfterEightOrTwentyFourHours()
    {
        var data = new[] { new StudentCacheDatum(Now.AddHours(-25), null) };
        Assert.True(StudentCacheFreshness.NeedsRefresh(data[0].FetchedAtUtc, Now, TimeSpan.FromHours(8)));
        Assert.Null(StudentCacheFreshness.OldestAffected(data, Now));
    }

    [Fact]
    public void WarnsOnlyForAffectedDataOlderThanTwentyFourHours()
    {
        var old = Now.AddHours(-25);
        var affected = new StudentCacheDatum(old, Now.AddMinutes(-1));
        var recent = new StudentCacheDatum(Now.AddHours(-23), Now.AddMinutes(-1));
        Assert.Equal(old, StudentCacheFreshness.OldestAffected([affected, recent], Now));
        Assert.Null(StudentCacheFreshness.OldestAffected([recent], Now));
        Assert.Null(StudentCacheFreshness.OldestAffected([new(Now.AddHours(-24), Now)], Now));
    }

    [Fact]
    public void SuccessfulUpdateAfterFailure_ClearsWarning()
    {
        var data = new[] { new StudentCacheDatum(Now.AddHours(-25), Now.AddHours(-26)) };
        Assert.Null(StudentCacheFreshness.OldestAffected(data, Now));
    }

    [Fact]
    public void MissingTimestampIsNotAStaleSuccessfulValue()
    {
        Assert.True(StudentCacheFreshness.NeedsRefresh(null, Now, TimeSpan.FromHours(8)));
        Assert.Null(StudentCacheFreshness.OldestAffected([new(null, Now)], Now));
    }

    [Fact]
    public void InvalidDataAloneIsNotReportedAsAnOutage()
    {
        var old = Now.AddHours(-25);
        Assert.Null(StudentCacheFreshness.OldestAffected([new(old, Now.AddMinutes(-1), "invalid_response")], Now));
        Assert.Equal(old, StudentCacheFreshness.OldestAffected([new(old, Now.AddMinutes(-1), "rate_limited")], Now));
    }

    [Fact]
    public async Task LegitimateNullContactValuesAreUsable()
    {
        var id = Guid.NewGuid();
        var store = new StudentCacheServiceTests.Store();
        store.Profiles[id] = new(id, 0, "contact")
        { DealState = StudentCacheComponentState.Available, ContactState = StudentCacheComponentState.Available,
          DealFetchedAtUtc = DateTimeOffset.UtcNow, ContactFetchedAtUtc = DateTimeOffset.UtcNow, FirstName = null, Email = null };
        var result = await new StudentCacheService(store, TimeProvider.System, TimeSpan.FromHours(8), 50).ReadAsync([id], default);
        Assert.False(result.Pending);
        Assert.Null(result.Profiles[id].FirstName);
        Assert.Null(result.Profiles[id].Email);
    }

    [Fact]
    public async Task ConfirmedArchivedDealIsExcludedWithoutBeingAnError()
    {
        var target = new StudentReference(Guid.NewGuid(), "deal", "contact");
        var store = new StudentCacheRefreshEngineTests.Store();
        var source = new StudentCacheRefreshEngineTests.Source { ArchivedDeal = true };
        var result = await new StudentCacheRefreshEngine(store, source, source, TimeProvider.System, "pipeline")
            .RefreshAsync([target], new(Guid.NewGuid(), 1, DateTimeOffset.UtcNow.AddMinutes(1)), default);
        Assert.Equal(1, result.Succeeded);
        Assert.Equal(StudentCacheComponentState.Excluded, store.Profiles[target.Id].DealState);
    }
}
