using Hub.Business.Students;
using Hub.Models.Students;
using Xunit;

namespace Hub.UnitTests.Students;

public sealed class StudentCacheServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task MissingProfile_EnqueuesOneCoalescedRequestAndStaysPending()
    {
        var store = new Store();
        var id = Guid.NewGuid();
        var service = new StudentCacheService(store, TimeProviderFor(Now), TimeSpan.FromHours(8), 50);
        var result = await service.ReadAsync([id], default);
        Assert.True(result.Pending);
        Assert.False(result.Partial);
        Assert.Empty(result.Profiles);
        Assert.Contains(("student", id.ToString("D")), store.Enqueued);
    }

    [Fact]
    public async Task AvailableStaleProfile_IsReturnedAndRefreshedWithoutWarning()
    {
        var id = Guid.NewGuid();
        var store = new Store();
        store.Profiles[id] = Available(id, Now.AddHours(-9));
        var result = await new StudentCacheService(store, TimeProviderFor(Now), TimeSpan.FromHours(8), 50).ReadAsync([id], default);
        Assert.False(result.Pending);
        Assert.Single(result.Profiles);
        Assert.Null(result.OldestAffectedAtUtc);
        Assert.Single(store.Enqueued);
    }

    [Fact]
    public async Task FailureAfterOldSuccess_OnlyWarnsForAffectedAvailableComponents()
    {
        var id = Guid.NewGuid();
        var store = new Store();
        var profile = Available(id, Now.AddHours(-25));
        profile.ContactLastFailureAtUtc = Now.AddMinutes(-1);
        profile.ContactFailureCategory = "unavailable";
        store.Profiles[id] = profile;
        var result = await new StudentCacheService(store, TimeProviderFor(Now), TimeSpan.FromHours(8), 50).ReadAsync([id], default);
        Assert.Equal(Now.AddHours(-25), result.OldestAffectedAtUtc);
    }

    [Fact]
    public async Task TerminalFailureWithAvailableData_ReturnsPartialWithoutRetryingImmediately()
    {
        var present = Guid.NewGuid();
        var missing = Guid.NewGuid();
        var store = new Store();
        store.Profiles[present] = Available(present, Now);
        var failed = new StudentCacheRefreshRequest(Guid.NewGuid(), "student", missing.ToString("D"), Now.AddMinutes(-1));
        failed.Finish(allTargetsProcessed: false, hadError: true, Now);
        store.Work[("student", missing.ToString("D"))] = failed;
        var result = await new StudentCacheService(store, TimeProviderFor(Now), TimeSpan.FromHours(8), 50).ReadAsync([present, missing], default);
        Assert.False(result.Pending);
        Assert.True(result.Partial);
        Assert.False(result.Unavailable);
        Assert.Empty(store.Enqueued);
    }

    [Fact]
    public async Task PendingSweepKeepsMissingProfileLoadingAfterPreviousFailure()
    {
        var id = Guid.NewGuid();
        var store = new Store();
        var failed = new StudentCacheRefreshRequest(Guid.NewGuid(), "student", id.ToString("D"), Now.AddHours(-1));
        failed.Finish(allTargetsProcessed: false, hadError: true, Now.AddHours(-1));
        store.Work[("student", id.ToString("D"))] = failed;
        store.Work[("sweep", "all")] = new StudentCacheRefreshRequest(Guid.NewGuid(), "sweep", "all", Now);
        var result = await new StudentCacheService(store, TimeProviderFor(Now), TimeSpan.FromHours(8), 50).ReadAsync([id], default);
        Assert.True(result.Pending);
        Assert.False(result.Unavailable);
    }

    [Fact]
    public async Task PollingWhileSweepIsPendingDoesNotEnqueueDuplicateSignals()
    {
        var id = Guid.NewGuid();
        var store = new Store();
        store.Work[("sweep", "all")] = new StudentCacheRefreshRequest(Guid.NewGuid(), "sweep", "all", Now);
        var result = await new StudentCacheService(store, TimeProviderFor(Now), TimeSpan.FromHours(8), 50).ReadAsync([id], default);
        Assert.True(result.Pending);
        Assert.Empty(store.Enqueued);
    }

    [Fact]
    public async Task MissingProfileCanRetryAfterFailureBackoff()
    {
        var id = Guid.NewGuid();
        var store = new Store();
        var failed = new StudentCacheRefreshRequest(Guid.NewGuid(), "student", id.ToString("D"), Now.AddMinutes(-4));
        failed.Finish(allTargetsProcessed: false, hadError: true, Now.AddMinutes(-3));
        store.Work[("student", id.ToString("D"))] = failed;
        var result = await new StudentCacheService(store, TimeProviderFor(Now), TimeSpan.FromHours(8), 50).ReadAsync([id], default);
        Assert.True(result.Pending);
        Assert.Single(store.Enqueued);
    }

    [Fact]
    public async Task LargeColdList_UsesOneSweepInsteadOfOneQueueWritePerStudent()
    {
        var store = new Store();
        var ids = Enumerable.Range(0, 50).Select(_ => Guid.NewGuid()).ToArray();
        var result = await new StudentCacheService(store, TimeProviderFor(Now), TimeSpan.FromHours(8), 100).ReadAsync(ids, default);
        Assert.True(result.Pending);
        Assert.Equal(("sweep", "all"), Assert.Single(store.Enqueued));
    }

    [Fact]
    public async Task LargeStaleList_CoalescesRefreshIntoOneSweep()
    {
        var store = new Store();
        for (var i = 0; i < 50; i++) { var id = Guid.NewGuid(); store.Profiles[id] = Available(id, Now.AddHours(-9)); }
        var result = await new StudentCacheService(store, TimeProviderFor(Now), TimeSpan.FromHours(8), 100)
            .ReadAsync(store.Profiles.Keys.ToArray(), default);
        Assert.False(result.Pending);
        Assert.Equal(50, result.Profiles.Count);
        Assert.Equal(("sweep", "all"), Assert.Single(store.Enqueued));
    }

    [Fact]
    public async Task StaleProfileWhileSweepRunsDoesNotAddIndividualRefresh()
    {
        var id = Guid.NewGuid();
        var store = new Store();
        store.Profiles[id] = Available(id, Now.AddHours(-9));
        store.Work[("sweep", "all")] = new StudentCacheRefreshRequest(Guid.NewGuid(), "sweep", "all", Now);
        var result = await new StudentCacheService(store, TimeProviderFor(Now), TimeSpan.FromHours(8), 50).ReadAsync([id], default);
        Assert.False(result.Pending);
        Assert.Single(result.Profiles);
        Assert.Empty(store.Enqueued);
    }

    [Fact]
    public async Task MissingRequiredCoordinatorKeepsInitialListPending()
    {
        var id = Guid.NewGuid();
        var store = new Store();
        var profile = Available(id, Now);
        profile.CoordinatorId = "owner";
        store.Profiles[id] = profile;
        var result = await new StudentCacheService(store, TimeProviderFor(Now), TimeSpan.FromHours(8), 50).ReadAsync([id], default);
        Assert.True(result.Pending);
        Assert.Empty(result.Profiles);
        Assert.Single(store.Enqueued);
    }

    [Fact]
    public async Task FailedRequiredCoordinatorMakesListPartialWhenOtherProfilesAreAvailable()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var store = new Store();
        var profile = Available(first, Now);
        profile.CoordinatorId = "owner";
        store.Profiles[first] = profile;
        store.Profiles[second] = Available(second, Now);
        store.Owners["owner"] = new StudentCrmOwnerCacheRecord { OwnerId = "owner", State = StudentCacheComponentState.Error, LastFailureAtUtc = Now };
        var result = await new StudentCacheService(store, TimeProviderFor(Now), TimeSpan.FromHours(8), 50).ReadAsync([first, second], default);
        Assert.True(result.Partial);
        Assert.Single(result.Profiles);
    }

    [Fact]
    public async Task InitialOwnerLookup_IsPendingAndUsesOnlyLocalAccountIdInQueue()
    {
        var accountId = Guid.NewGuid();
        var store = new Store();
        var result = await new StudentCacheService(store, TimeProviderFor(Now), TimeSpan.FromHours(8), 50)
            .ReadOwnerAsync(accountId, default);
        Assert.Equal(StudentCacheLoadState.Pending, result.State);
        Assert.Equal(("owner-lookup", accountId.ToString("D")), Assert.Single(store.Enqueued));
    }

    [Theory]
    [InlineData(OwnerLookupOutcome.NotFound)]
    [InlineData(OwnerLookupOutcome.Ambiguous)]
    public async Task FreshNegativeOwnerLookup_IsReusedWithoutAnotherRequest(OwnerLookupOutcome outcome)
    {
        var accountId = Guid.NewGuid();
        var store = new Store();
        var lookup = new StudentCrmOwnerLookupRecord(accountId);
        lookup.RecordSuccess(outcome, null, Now.AddHours(-7));
        store.Lookups[accountId] = lookup;
        var result = await new StudentCacheService(store, TimeProviderFor(Now), TimeSpan.FromHours(8), 50)
            .ReadOwnerAsync(accountId, default);
        Assert.Equal(StudentCacheLoadState.Unavailable, result.State);
        Assert.Empty(store.Enqueued);
    }

    [Fact]
    public async Task OwnerLookupFailureWaitsForBackoffWithoutBecomingNegative()
    {
        var accountId = Guid.NewGuid();
        var store = new Store();
        var lookup = new StudentCrmOwnerLookupRecord(accountId);
        lookup.RecordFailure("unavailable", Now.AddMinutes(-1), Now.AddMinutes(1));
        store.Lookups[accountId] = lookup;
        var result = await new StudentCacheService(store, TimeProviderFor(Now), TimeSpan.FromHours(8), 50)
            .ReadOwnerAsync(accountId, default);
        Assert.Equal(StudentCacheLoadState.Unavailable, result.State);
        Assert.Equal(OwnerLookupOutcome.None, lookup.Outcome);
        Assert.Empty(store.Enqueued);
    }

    [Fact]
    public async Task OwnerWhoseCrmEmailChangedIsNotUsedForTheSession()
    {
        var accountId = Guid.NewGuid();
        var store = new Store();
        var lookup = new StudentCrmOwnerLookupRecord(accountId);
        lookup.RecordSuccess(OwnerLookupOutcome.Found, "owner", Now);
        store.Lookups[accountId] = lookup;
        store.Targets[accountId] = new(accountId, "original@example.test", lookup.LookupGeneration);
        store.Owners["owner"] = new StudentCrmOwnerCacheRecord
        { OwnerId = "owner", Email = "changed@example.test", State = StudentCacheComponentState.Available, FetchedAtUtc = Now };
        var result = await new StudentCacheService(store, TimeProviderFor(Now), TimeSpan.FromHours(8), 50).ReadOwnerAsync(accountId, default);
        Assert.Equal(StudentCacheLoadState.Pending, result.State);
        Assert.Null(result.Owner);
        Assert.Equal(("owner-lookup", accountId.ToString("D")), Assert.Single(store.Enqueued));
    }

    [Theory]
    [InlineData(StudentCacheReadScope.Profile)]
    [InlineData(StudentCacheReadScope.Directory)]
    [InlineData(StudentCacheReadScope.Authorization)]
    [InlineData(StudentCacheReadScope.ActiveDirectory)]
    [InlineData(StudentCacheReadScope.Contact)]
    public async Task ExistingScopesDoNotRequirePeriodCoverage(StudentCacheReadScope scope)
    {
        var id = Guid.NewGuid();
        var store = new Store();
        var profile = Available(id, Now);
        profile.State = "Activo";
        store.Profiles[id] = profile;
        var result = await new StudentCacheService(store, TimeProviderFor(Now), TimeSpan.FromHours(8), 50)
            .ReadAsync([id], default, scope);
        Assert.False(result.Pending);
        Assert.Single(result.Profiles);
        Assert.Empty(store.Enqueued);
    }

    [Fact]
    public async Task ReportScopeRequestsPeriodCoverageForOldProfile()
    {
        var id = Guid.NewGuid();
        var store = new Store();
        store.Profiles[id] = Available(id, Now);
        store.Profiles[id].State = "Activo";
        var result = await new StudentCacheService(store, TimeProviderFor(Now), TimeSpan.FromHours(8), 50)
            .ReadAsync([id], default, StudentCacheReadScope.Report);
        Assert.True(result.Pending);
        Assert.Empty(result.Profiles);
        Assert.Contains(("student", id.ToString("D")), store.Enqueued);
    }

    [Fact]
    public async Task ReportScopeAcceptsConfirmedEmptyPeriod()
    {
        var id = Guid.NewGuid();
        var store = new Store();
        store.Profiles[id] = Available(id, Now);
        store.Profiles[id].State = "Activo";
        store.Profiles[id].PeriodRead = true;
        store.Profiles[id].PeriodFetchedAtUtc = Now;
        store.Profiles[id].Period = null;
        var result = await new StudentCacheService(store, TimeProviderFor(Now), TimeSpan.FromHours(8), 50)
            .ReadAsync([id], default, StudentCacheReadScope.Report);
        Assert.False(result.Pending);
        Assert.Single(result.Profiles);
    }

    [Fact]
    public async Task ReportDoesNotTreatUnknownPipelineAsAConfirmedExclusion()
    {
        var id = Guid.NewGuid();
        var store = new Store();
        store.Profiles[id] = Available(id, Now);
        store.Profiles[id].Archived = false;
        store.Profiles[id].Pipeline = null;
        store.Profiles[id].DealState = StudentCacheComponentState.Excluded;
        var result = await new StudentCacheService(store, TimeProviderFor(Now), TimeSpan.FromHours(8), 50)
            .ReadAsync([id], default, StudentCacheReadScope.Report);
        Assert.True(result.Pending);
        Assert.Empty(result.Profiles);
    }

    [Fact]
    public async Task ReportDoesNotTreatUnknownStateAsAnInactiveBusiness()
    {
        var id = Guid.NewGuid();
        var store = new Store();
        store.Profiles[id] = Available(id, Now);
        store.Profiles[id].State = null;
        store.Profiles[id].PeriodRead = true;
        store.Profiles[id].PeriodFetchedAtUtc = Now;
        var result = await new StudentCacheService(store, TimeProviderFor(Now), TimeSpan.FromHours(8), 50)
            .ReadAsync([id], default, StudentCacheReadScope.Report);
        Assert.True(result.Pending);
        Assert.Empty(result.Profiles);
    }

    [Fact]
    public async Task ReportFirstLoadQueuesCacheWithoutReturningFigures()
    {
        var id = Guid.NewGuid();
        var store = new Store();
        var result = await new StudentCacheService(store, TimeProviderFor(Now), TimeSpan.FromHours(8), 50)
            .ReadAsync([id], default, StudentCacheReadScope.Report);
        Assert.True(result.Pending);
        Assert.Empty(result.Profiles);
        Assert.Contains(("student", id.ToString("D")), store.Enqueued);
    }

    [Fact]
    public async Task ReportSignalsPartialWhenPeriodCoverageFailsForOneBusiness()
    {
        var good = Guid.NewGuid();
        var missing = Guid.NewGuid();
        var store = new Store();
        store.Profiles[good] = Available(good, Now);
        store.Profiles[good].State = "Activo";
        store.Profiles[good].PeriodRead = true;
        store.Profiles[good].PeriodFetchedAtUtc = Now;
        store.Profiles[missing] = Available(missing, Now);
        store.Profiles[missing].State = "Activo";
        var failed = new StudentCacheRefreshRequest(Guid.NewGuid(), "student", missing.ToString("D"), Now.AddMinutes(-1));
        failed.Finish(false, true, Now);
        store.Work[("student", missing.ToString("D"))] = failed;
        var result = await new StudentCacheService(store, TimeProviderFor(Now), TimeSpan.FromHours(8), 50)
            .ReadAsync([good, missing], default, StudentCacheReadScope.Report);
        Assert.False(result.Pending);
        Assert.True(result.Partial);
        Assert.Single(result.Profiles);
    }

    [Fact]
    public async Task ReportUsesPeriodSuccessTimeForOutageWarning()
    {
        var id = Guid.NewGuid();
        var store = new Store();
        var profile = Available(id, Now);
        profile.State = "Activo";
        profile.PeriodRead = true;
        profile.PeriodFetchedAtUtc = Now.AddHours(-25);
        profile.PeriodLastFailureAtUtc = Now.AddMinutes(-1);
        profile.PeriodFailureCategory = "unavailable";
        store.Profiles[id] = profile;
        var result = await new StudentCacheService(store, TimeProviderFor(Now), TimeSpan.FromHours(8), 50)
            .ReadAsync([id], default, StudentCacheReadScope.Report);
        Assert.Equal(Now.AddHours(-25), result.OldestAffectedAtUtc);
    }

    [Fact]
    public async Task ReportMarksInvalidLatestPeriodReadingAsPartial()
    {
        var id = Guid.NewGuid();
        var store = new Store();
        var profile = Available(id, Now);
        profile.State = "Activo";
        profile.PeriodRead = true;
        profile.PeriodFetchedAtUtc = Now.AddHours(-1);
        profile.PeriodLastFailureAtUtc = Now;
        profile.PeriodFailureCategory = "invalid_response";
        store.Profiles[id] = profile;
        var result = await new StudentCacheService(store, TimeProviderFor(Now), TimeSpan.FromHours(8), 50)
            .ReadAsync([id], default, StudentCacheReadScope.Report);
        Assert.True(result.Partial);
    }

    private static StudentCrmCacheRecord Available(Guid id, DateTimeOffset at) => new(id, 0, "contact")
    {
        DealState = StudentCacheComponentState.Available, ContactState = StudentCacheComponentState.Available,
        DealFetchedAtUtc = at, ContactFetchedAtUtc = at
    };

    private static TimeProvider TimeProviderFor(DateTimeOffset now) => new FixedClock(now);
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow() => now; }

    internal sealed class Store : IStudentCacheRepository
    {
        public Dictionary<Guid, StudentCrmCacheRecord> Profiles { get; } = [];
        public int ProfileReadCalls { get; private set; }
        public int WorkReadCalls { get; private set; }
        public Dictionary<(string Kind, string Key), StudentCacheRefreshRequest> Work { get; } = [];
        public Dictionary<Guid, StudentCrmOwnerLookupRecord> Lookups { get; } = [];
        public Dictionary<Guid, StudentOwnerLookupTarget> Targets { get; } = [];
        public Dictionary<string, StudentCrmOwnerCacheRecord> Owners { get; } = [];
        public List<(string Kind, string Key)> Enqueued { get; } = [];
        public Task<IReadOnlyDictionary<Guid, StudentCrmCacheRecord>> ReadProfilesAsync(IReadOnlyList<Guid> ids, CancellationToken ct)
        {
            ProfileReadCalls++;
            return Task.FromResult<IReadOnlyDictionary<Guid, StudentCrmCacheRecord>>(Profiles.Where(x => ids.Contains(x.Key)).ToDictionary());
        }
        public Task<bool> EnqueueAsync(string kind, string key, int capacity, DateTimeOffset now, CancellationToken ct)
        { Enqueued.Add((kind, key)); return Task.FromResult(true); }
        public Task<IReadOnlyDictionary<string, StudentCacheRefreshRequest>> ReadLatestWorkAsync(string kind, IReadOnlyList<string> keys, CancellationToken ct)
        {
            WorkReadCalls++;
            return Task.FromResult<IReadOnlyDictionary<string, StudentCacheRefreshRequest>>(Work.Where(x => x.Key.Kind == kind && keys.Contains(x.Key.Key))
                .ToDictionary(x => x.Key.Key, x => x.Value));
        }
        public Task<StudentCrmOwnerCacheRecord?> FindOwnerAsync(string id, CancellationToken ct) => Task.FromResult(Owners.GetValueOrDefault(id));
        public Task<IReadOnlyDictionary<string, StudentCrmOwnerCacheRecord>> ReadOwnersAsync(IReadOnlyList<string> ids, CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<string, StudentCrmOwnerCacheRecord>>(Owners.Where(x => ids.Contains(x.Key)).ToDictionary());
        public Task<StudentCrmOwnerLookupRecord?> FindOwnerLookupAsync(Guid id, CancellationToken ct) => Task.FromResult(Lookups.GetValueOrDefault(id));
        public Task<StudentOwnerLookupTarget?> FindOwnerLookupTargetAsync(Guid id, CancellationToken ct) => Task.FromResult(Targets.GetValueOrDefault(id));
        public Task<bool> PublishOwnerLookupAsync(StudentOwnerLookupTarget target, StudentCrmOwnerLookupResult result, Guid holder, long generation, CancellationToken ct, Guid? workId = null) => throw new NotImplementedException();
        public Task<bool> PublishOwnerLookupFailureAsync(StudentOwnerLookupTarget target, string category, TimeSpan backoff, Guid holder, long generation, CancellationToken ct, Guid? workId = null) => throw new NotImplementedException();
        public Task<bool> PublishProfileAsync(StudentCrmCacheRecord snapshot, Guid holder, long generation, CancellationToken ct) => throw new NotImplementedException();
        public Task<bool> PublishOwnerAsync(StudentCrmOwnerCacheRecord snapshot, Guid holder, long generation, CancellationToken ct) => throw new NotImplementedException();
        public Task<StudentCacheBatchResult?> PublishWorkBatchAsync(Guid id, IReadOnlyList<StudentCacheBatchEntry> items, Guid holder, long generation, CancellationToken ct) => throw new NotImplementedException();
        public Task<bool> RecordWorkTargetAsync(Guid id, Guid target, bool succeeded, Guid holder, long generation, CancellationToken ct) => throw new NotImplementedException();
        public Task<StudentCacheLeaseToken?> AcquireLeaseAsync(Guid holder, TimeSpan duration, CancellationToken ct) => throw new NotImplementedException();
        public Task<StudentCacheLeaseToken?> RenewLeaseAsync(Guid holder, long generation, TimeSpan duration, CancellationToken ct) => throw new NotImplementedException();
        public Task<bool> ReleaseLeaseAsync(Guid holder, long generation, CancellationToken ct) => throw new NotImplementedException();
        public Task DeferCrmRequestsAsync(TimeSpan duration, CancellationToken ct) => throw new NotImplementedException();
        public Task<StudentCacheScheduleResult> ScheduleDueAsync(Guid holder, long generation, int interval, int capacity, CancellationToken ct) => throw new NotImplementedException();
        public Task<StudentCacheRefreshRequest?> ClaimWorkAsync(Guid holder, long generation, int attempts, CancellationToken ct) => throw new NotImplementedException();
        public Task<bool> CompleteWorkAsync(StudentCacheRefreshRequest work, Guid holder, long generation, CancellationToken ct) => throw new NotImplementedException();
    }
}
