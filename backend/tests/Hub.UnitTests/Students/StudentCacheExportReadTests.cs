using Hub.Business.Students;
using Hub.Models.Students;
using Xunit;

namespace Hub.UnitTests.Students;

public sealed class StudentCacheExportReadTests
{
    [Fact]
    public async Task SnapshotReadDoesNotQueueMissingDataButOrdinaryReadDoes()
    {
        var id = Guid.NewGuid();
        var store = new StudentCacheServiceTests.Store();
        var cache = new StudentCacheService(store, TimeProvider.System, TimeSpan.FromHours(8), 100);

        var snapshot = await cache.ReadForSnapshotAsync([id], default, StudentCacheReadScope.IndividualResults);
        Assert.Empty(store.Enqueued);
        Assert.Equal(0, store.WorkReadCalls);
        Assert.True(snapshot.Pending || snapshot.Unavailable || snapshot.Partial);
        await cache.ReadAsync([id], default, StudentCacheReadScope.IndividualResults);
        Assert.NotEmpty(store.Enqueued);
    }

    [Fact]
    public async Task SnapshotReadKeepsUsableDataAndDoesNotQueueStaleRefresh()
    {
        var id = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var store = new StudentCacheServiceTests.Store();
        store.Profiles[id] = new StudentCrmCacheRecord(id, 0, "contact")
        {
            State = "Activo", Pipeline = "pipeline", Archived = false,
            DealState = StudentCacheComponentState.Available, DealFetchedAtUtc = now.AddHours(-9),
            ContactState = StudentCacheComponentState.Available, ContactFetchedAtUtc = now.AddHours(-9),
            PeriodRead = true, PeriodFetchedAtUtc = now.AddHours(-9)
        };
        var cache = new StudentCacheService(store, TimeProvider.System, TimeSpan.FromHours(8), 100);
        var snapshot = await cache.ReadForSnapshotAsync([id], default, StudentCacheReadScope.IndividualResults);
        Assert.Single(snapshot.Profiles);
        Assert.Empty(store.Enqueued);
        Assert.Equal(0, store.WorkReadCalls);
        var ordinary = await cache.ReadAsync([id], default, StudentCacheReadScope.IndividualResults);
        Assert.Single(ordinary.Profiles);
        Assert.NotEmpty(store.Enqueued);
    }
}
