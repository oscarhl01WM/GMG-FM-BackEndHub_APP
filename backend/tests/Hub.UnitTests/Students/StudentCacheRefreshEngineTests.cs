using Hub.Business.Students;
using Hub.Models.Students;
using Xunit;

namespace Hub.UnitTests.Students;

public sealed class StudentCacheRefreshEngineTests
{
    [Fact]
    public async Task TwoDealsSharingContactRemainSeparateAndUseOneContactRead()
    {
        var first = new StudentReference(Guid.NewGuid(), "deal-a", "contact", 1);
        var second = new StudentReference(Guid.NewGuid(), "deal-b", "contact", 2);
        var store = new Store();
        var source = new Source();
        var engine = new StudentCacheRefreshEngine(store, source, source, TimeProvider.System, "pipeline");
        var result = await engine.RefreshAsync([first, second], new(Guid.NewGuid(), 1, DateTimeOffset.UtcNow.AddMinutes(1)), default);
        Assert.Equal(2, result.Succeeded);
        Assert.Equal(["contact"], source.ContactIds);
        Assert.Equal(2, store.Profiles.Count);
        Assert.Equal("deal-a", store.Profiles[first.Id].Specialty);
        Assert.Equal("deal-b", store.Profiles[second.Id].Specialty);
    }

    [Fact]
    public async Task ContactFailureKeepsPreviousSuccessAndDoesNotRefreshItsTimestamp()
    {
        var target = new StudentReference(Guid.NewGuid(), "deal-a", "contact", 0);
        var previous = DateTimeOffset.UtcNow.AddDays(-2);
        var store = new Store();
        store.Profiles[target.Id] = new(target.Id, 0, "contact")
        { FirstName = "Anterior", ContactFetchedAtUtc = previous, ContactState = StudentCacheComponentState.Available };
        var source = new Source { FailContacts = true };
        var result = await new StudentCacheRefreshEngine(store, source, source, TimeProvider.System, "pipeline")
            .RefreshAsync([target], new(Guid.NewGuid(), 1, DateTimeOffset.UtcNow.AddMinutes(1)), default);
        Assert.Equal(1, result.Failed);
        Assert.Equal("Anterior", store.Profiles[target.Id].FirstName);
        Assert.Equal(previous, store.Profiles[target.Id].ContactFetchedAtUtc);
        Assert.NotNull(store.Profiles[target.Id].ContactLastFailureAtUtc);
    }

    [Fact]
    public async Task RecentContactFailureIsNotRetriedOrExtendedByAnotherSweep()
    {
        var target = new StudentReference(Guid.NewGuid(), "deal-a", "contact", 0);
        var failure = DateTimeOffset.UtcNow.AddMinutes(-1);
        var store = new Store();
        store.Profiles[target.Id] = new(target.Id, 0, "contact")
        { FirstName = "Anterior", ContactFetchedAtUtc = failure.AddHours(-9), ContactState = StudentCacheComponentState.Available,
          ContactLastFailureAtUtc = failure };
        var source = new Source();
        var result = await new StudentCacheRefreshEngine(store, source, source, TimeProvider.System, "pipeline")
            .RefreshAsync([target], new(Guid.NewGuid(), 1, DateTimeOffset.UtcNow.AddMinutes(1)), default);
        Assert.Empty(source.ContactIds);
        Assert.Equal(1, result.Failed);
        Assert.Equal(failure, store.Profiles[target.Id].ContactLastFailureAtUtc);
    }

    [Fact]
    public async Task InvalidResponseKeepsLastValueWithoutClaimingHubSpotIsUnavailable()
    {
        var target = new StudentReference(Guid.NewGuid(), "deal-a", "contact", 0);
        var store = new Store();
        store.Profiles[target.Id] = new(target.Id, 0, "contact")
        { FirstName = "Anterior", ContactFetchedAtUtc = DateTimeOffset.UtcNow.AddHours(-25), ContactState = StudentCacheComponentState.Available };
        var source = new Source { FailContacts = true, FailureCategory = "invalid_response" };
        await new StudentCacheRefreshEngine(store, source, source, TimeProvider.System, "pipeline")
            .RefreshAsync([target], new(Guid.NewGuid(), 1, DateTimeOffset.UtcNow.AddMinutes(1)), default);
        Assert.Equal("invalid_response", store.Profiles[target.Id].ContactFailureCategory);
        var read = await new StudentCacheService(store, TimeProvider.System, TimeSpan.FromHours(8), 50).ReadAsync([target.Id], default);
        Assert.Null(read.OldestAffectedAtUtc);
    }

    [Theory]
    [InlineData("2026-2027")]
    [InlineData(null)]
    public async Task SuccessfulDealRefreshRecordsPeriodCoverage(string? period)
    {
        var target = new StudentReference(Guid.NewGuid(), "deal-a", "contact", 0);
        var store = new Store();
        var source = new Source { Period = period };
        var result = await new StudentCacheRefreshEngine(store, source, source, TimeProvider.System, "pipeline")
            .RefreshAsync([target], new(Guid.NewGuid(), 1, DateTimeOffset.UtcNow.AddMinutes(1)), default);
        Assert.Equal(1, result.Succeeded);
        Assert.True(store.Profiles[target.Id].PeriodRead);
        Assert.Equal(period, store.Profiles[target.Id].Period);
    }

    [Fact]
    public async Task FailedDealRefreshPreservesPeriodAndItsSuccessTime()
    {
        var target = new StudentReference(Guid.NewGuid(), "deal-a", "contact", 0);
        var previous = DateTimeOffset.UtcNow.AddDays(-2);
        var store = new Store();
        store.Profiles[target.Id] = new(target.Id, 0, "contact")
        { Period = "2026", PeriodRead = true, State = "Activo", Pipeline = "pipeline",
          DealFetchedAtUtc = previous, DealState = StudentCacheComponentState.Available };
        var source = new Source { FailDeals = true };
        var result = await new StudentCacheRefreshEngine(store, source, source, TimeProvider.System, "pipeline")
            .RefreshAsync([target], new(Guid.NewGuid(), 1, DateTimeOffset.UtcNow.AddMinutes(1)), default);
        Assert.Equal(1, result.Failed);
        Assert.True(store.Profiles[target.Id].PeriodRead);
        Assert.Equal("2026", store.Profiles[target.Id].Period);
        Assert.Equal(previous, store.Profiles[target.Id].DealFetchedAtUtc);
    }

    internal sealed class Source : IStudentCrmBatchReader, IStudentCrmOwnerReader
    {
        public bool FailContacts { get; set; }
        public bool FailDeals { get; set; }
        public string? Period { get; set; }
        public bool ArchivedDeal { get; set; }
        public string FailureCategory { get; set; } = "unavailable";
        public int ContactReadCalls { get; private set; }
        public Action? OnContactsRead { get; set; }
        public string[] ContactIds { get; private set; } = [];
        public Task<StudentCrmBatch<StudentContactProjection>> ReadCacheContactsAsync(IReadOnlyList<string> ids, CancellationToken ct)
        {
            ContactIds = ids.ToArray();
            ContactReadCalls++;
            OnContactsRead?.Invoke();
            if (FailContacts) throw StudentCrmFailure.Create(FailureCategory);
            return Task.FromResult(new StudentCrmBatch<StudentContactProjection>(ids.ToDictionary(x => x, _ => new StudentContactProjection("Nombre", null, null, null, null)), new HashSet<string>()));
        }
        public Task<StudentCrmBatch<StudentDealProjection>> ReadCacheDealsAsync(IReadOnlyList<string> ids, CancellationToken ct)
        {
            if (FailDeals) throw StudentCrmFailure.Create(FailureCategory);
            return Task.FromResult(new StudentCrmBatch<StudentDealProjection>(ids.ToDictionary(x => x, x => new StudentDealProjection("Activo", "pipeline", null, x, null, ArchivedDeal, Period, true)), new HashSet<string>()));
        }
        public Task<StudentContactProjection> ReadCacheContactAsync(string id, CancellationToken ct) => throw new NotImplementedException();
        public Task<StudentDealProjection?> ReadCacheDealAsync(string id, CancellationToken ct) => throw new NotImplementedException();
        public Task<StudentCrmOwnerLookupResult> FindCacheOwnerByEmailAsync(string email, CancellationToken ct) => throw new NotImplementedException();
        public Task<StudentCrmOwnerProjection?> FindCacheOwnerByIdAsync(string id, CancellationToken ct) => throw new NotImplementedException();
    }

    internal sealed class Store : IStudentCacheRepository
    {
        public Dictionary<Guid, StudentCrmCacheRecord> Profiles { get; } = [];
        public StudentCacheRefreshRequest? Completed { get; private set; }
        public StudentCacheLeaseToken? Lease { get; set; }
        public int LeaseAcquisitions { get; private set; }
        public Task<IReadOnlyDictionary<Guid, StudentCrmCacheRecord>> ReadProfilesAsync(IReadOnlyList<Guid> ids, CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<Guid, StudentCrmCacheRecord>>(Profiles.Where(x => ids.Contains(x.Key)).ToDictionary());
        public Task<bool> PublishProfileAsync(StudentCrmCacheRecord snapshot, Guid holder, long generation, CancellationToken ct) { Profiles[snapshot.StudentId] = snapshot; return Task.FromResult(true); }
        public Task<StudentCacheBatchResult?> PublishWorkBatchAsync(Guid id, IReadOnlyList<StudentCacheBatchEntry> items, Guid holder, long generation, CancellationToken ct)
        {
            foreach (var item in items) Profiles[item.Profile.StudentId] = item.Profile;
            return Task.FromResult<StudentCacheBatchResult?>(new(items.Count(item => item.SourceSucceeded), items.Count(item => !item.SourceSucceeded)));
        }
        public Task<bool> RecordWorkTargetAsync(Guid id, Guid target, bool succeeded, Guid holder, long generation, CancellationToken ct) => Task.FromResult(true);
        public Task<StudentCrmOwnerCacheRecord?> FindOwnerAsync(string id, CancellationToken ct) => Task.FromResult<StudentCrmOwnerCacheRecord?>(null);
        public Task<IReadOnlyDictionary<string, StudentCrmOwnerCacheRecord>> ReadOwnersAsync(IReadOnlyList<string> ids, CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<string, StudentCrmOwnerCacheRecord>>(new Dictionary<string, StudentCrmOwnerCacheRecord>());
        public Task<bool> PublishOwnerAsync(StudentCrmOwnerCacheRecord snapshot, Guid holder, long generation, CancellationToken ct) => Task.FromResult(true);
        public Task<StudentCrmOwnerLookupRecord?> FindOwnerLookupAsync(Guid id, CancellationToken ct) => throw new NotImplementedException();
        public Task<StudentOwnerLookupTarget?> FindOwnerLookupTargetAsync(Guid id, CancellationToken ct) => throw new NotImplementedException();
        public Task<bool> PublishOwnerLookupAsync(StudentOwnerLookupTarget target, StudentCrmOwnerLookupResult result, Guid holder, long generation, CancellationToken ct, Guid? workId = null) => throw new NotImplementedException();
        public Task<bool> PublishOwnerLookupFailureAsync(StudentOwnerLookupTarget target, string category, TimeSpan backoff, Guid holder, long generation, CancellationToken ct, Guid? workId = null) => throw new NotImplementedException();
        public Task<IReadOnlyDictionary<string, StudentCacheRefreshRequest>> ReadLatestWorkAsync(string kind, IReadOnlyList<string> keys, CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<string, StudentCacheRefreshRequest>>(new Dictionary<string, StudentCacheRefreshRequest>());
        public Task<bool> EnqueueAsync(string kind, string key, int capacity, DateTimeOffset now, CancellationToken ct) => throw new NotImplementedException();
        public Task<StudentCacheLeaseToken?> AcquireLeaseAsync(Guid holder, TimeSpan duration, CancellationToken ct) { LeaseAcquisitions++; return Task.FromResult(Lease is null ? null : Lease with { HolderId = holder }); }
        public Task<StudentCacheLeaseToken?> RenewLeaseAsync(Guid holder, long generation, TimeSpan duration, CancellationToken ct) => throw new NotImplementedException();
        public Task<bool> ReleaseLeaseAsync(Guid holder, long generation, CancellationToken ct) => Task.FromResult(true);
        public Task DeferCrmRequestsAsync(TimeSpan duration, CancellationToken ct) => throw new NotImplementedException();
        public Task<StudentCacheScheduleResult> ScheduleDueAsync(Guid holder, long generation, int interval, int capacity, CancellationToken ct) => throw new NotImplementedException();
        public Task<StudentCacheRefreshRequest?> ClaimWorkAsync(Guid holder, long generation, int attempts, CancellationToken ct) => throw new NotImplementedException();
        public Task<bool> CompleteWorkAsync(StudentCacheRefreshRequest work, Guid holder, long generation, CancellationToken ct) { Completed = work; return Task.FromResult(true); }
    }
}
