using Hub.Models.Students;

namespace Hub.Business.Students;

public sealed record StudentCacheReadResult(IReadOnlyDictionary<Guid, StudentCrmCacheRecord> Profiles,
    bool Pending, bool Partial, bool Unavailable, DateTimeOffset? OldestAffectedAtUtc,
    IReadOnlyDictionary<string, StudentCrmOwnerCacheRecord> Owners);
public enum StudentCacheLoadState { Available, Pending, Unavailable }
public enum StudentCacheReadScope { Profile, Directory, Authorization, ActiveDirectory, Contact, Report, IndividualResults }
public sealed record StudentCacheOwnerResult(StudentCacheLoadState State, StudentCrmOwnerCacheRecord? Owner,
    DateTimeOffset? OldestAffectedAtUtc);

/// <summary>Lee únicamente identidades ya autorizadas y señala las cargas requeridas.</summary>
public sealed class StudentCacheService
{
    private static readonly TimeSpan FailureBackoff = TimeSpan.FromMinutes(2);
    private const int SweepThreshold = 20;
    private readonly IStudentCacheRepository repository;
    private readonly TimeProvider clock;
    private readonly TimeSpan interval;
    private readonly int capacity;

    public StudentCacheService(IStudentCacheRepository repository, TimeProvider clock, TimeSpan interval, int capacity)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(clock);
        if (interval <= TimeSpan.Zero || interval > TimeSpan.FromHours(8)) throw new ArgumentOutOfRangeException(nameof(interval));
        if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
        this.repository = repository;
        this.clock = clock;
        this.interval = interval;
        this.capacity = capacity;
    }

    public Task<StudentCacheReadResult> ReadAsync(IReadOnlyList<Guid> authorizedIds, CancellationToken cancellationToken,
        StudentCacheReadScope scope = StudentCacheReadScope.Profile) =>
        ReadCoreAsync(authorizedIds, cancellationToken, scope, true);

    /// <summary>Lee la caché sin encolar refrescos dentro de una captura transaccional.</summary>
    public Task<StudentCacheReadResult> ReadForSnapshotAsync(IReadOnlyList<Guid> authorizedIds, CancellationToken cancellationToken,
        StudentCacheReadScope scope = StudentCacheReadScope.Profile) =>
        ReadCoreAsync(authorizedIds, cancellationToken, scope, false);

    private async Task<StudentCacheReadResult> ReadCoreAsync(IReadOnlyList<Guid> authorizedIds, CancellationToken cancellationToken,
        StudentCacheReadScope scope, bool scheduleRefresh)
    {
        ArgumentNullException.ThrowIfNull(authorizedIds);
        var ids = authorizedIds.Distinct().ToArray();
        var now = clock.GetUtcNow();
        var cached = await repository.ReadProfilesAsync(ids, cancellationToken);
        var missing = ids.Where(id => !cached.TryGetValue(id, out var profile) || !Usable(profile, scope)).ToArray();
        // La captura no consulta la cola: los refrescos se preparan antes de la transacción.
        IReadOnlyDictionary<string, StudentCacheRefreshRequest> work = scheduleRefresh
            ? await repository.ReadLatestWorkAsync("student", missing.Select(Key).ToArray(), cancellationToken)
            : new Dictionary<string, StudentCacheRefreshRequest>();
        var sweepPending = false;
        if (scheduleRefresh && missing.Length > 0)
        {
            var sweep = await repository.ReadLatestWorkAsync("sweep", ["all"], cancellationToken);
            sweepPending = sweep.TryGetValue("all", out var existingSweep) &&
                existingSweep.State is StudentCacheWorkState.Pending or StudentCacheWorkState.Running;
        }
        var pending = false;
        var failed = false;
        var unsignaledCount = missing.Count(id => !work.TryGetValue(Key(id), out var item) || CanRetry(item, now));
        bool? bulkSignal = sweepPending ? true : scheduleRefresh ? null : false;
        if (!sweepPending && unsignaledCount > SweepThreshold && scheduleRefresh)
            bulkSignal = await repository.EnqueueAsync("sweep", "all", capacity, now, cancellationToken);
        if (bulkSignal == true) sweepPending = true;
        foreach (var id in missing)
        {
            if (work.TryGetValue(Key(id), out var existing))
            {
                if (existing.State is StudentCacheWorkState.Pending or StudentCacheWorkState.Running) { pending = true; continue; }
                if (sweepPending) { pending = true; continue; }
                if (CanRetry(existing, now))
                {
                    if (bulkSignal ?? await SignalAsync(id, now, cancellationToken)) pending = true;
                    else failed = true;
                    continue;
                }
                failed = true;
                continue;
            }
            if (sweepPending) { pending = true; continue; }
            if (bulkSignal ?? await SignalAsync(id, now, cancellationToken)) pending = true;
            else failed = true;
        }

        var available = cached.Where(entry => Usable(entry.Value, scope)).ToDictionary(entry => entry.Key, entry => entry.Value);
        var usedData = new List<StudentCacheDatum>();
        var refresh = new List<Guid>();
        var ownerIds = available.Values.Where(profile => NeedsOwner(profile, scope) &&
                !string.IsNullOrWhiteSpace(profile.CoordinatorId)).Select(profile => profile.CoordinatorId!).Distinct(StringComparer.Ordinal).ToArray();
        var owners = await repository.ReadOwnersAsync(ownerIds, cancellationToken);
        var missingOwners = new List<Guid>();
        foreach (var (id, profile) in available.ToArray())
        {
            if (NeedsOwner(profile, scope) && profile.CoordinatorId is { Length: > 0 } ownerId &&
                !string.IsNullOrWhiteSpace(ownerId))
            {
                if (!owners.TryGetValue(ownerId, out var owner) || owner.FetchedAtUtc is null ||
                    owner.State is not (StudentCacheComponentState.Available or StudentCacheComponentState.Excluded))
                {
                    var recentOwnerFailure = owner?.LastFailureAtUtc is { } failure && failure <= now && now - failure < FailureBackoff;
                    if (scope == StudentCacheReadScope.Authorization)
                    {
                        if (!recentOwnerFailure) refresh.Add(id);
                    }
                    else
                    {
                        available.Remove(id);
                        if (recentOwnerFailure) failed = true;
                        else missingOwners.Add(id);
                        continue;
                    }
                }
                else
                {
                    usedData.Add(new(owner.FetchedAtUtc, owner.LastFailureAtUtc, owner.FailureCategory));
                    if (StudentCacheFreshness.NeedsRefresh(owner.FetchedAtUtc, now, interval) &&
                        (owner.LastFailureAtUtc is null || owner.LastFailureAtUtc > now || now - owner.LastFailureAtUtc >= FailureBackoff)) refresh.Add(id);
                }
            }
            usedData.Add(new(profile.DealFetchedAtUtc, profile.DealLastFailureAtUtc, profile.DealFailureCategory));
            if (NeedsContact(profile, scope))
                usedData.Add(new(profile.ContactFetchedAtUtc, profile.ContactLastFailureAtUtc, profile.ContactFailureCategory));
            if (NeedsPeriod(profile, scope))
                usedData.Add(new(profile.PeriodFetchedAtUtc, profile.PeriodLastFailureAtUtc, profile.PeriodFailureCategory));
            var staleDeal = StudentCacheFreshness.NeedsRefresh(profile.DealFetchedAtUtc, now, interval);
            var staleContact = NeedsContact(profile, scope) &&
                StudentCacheFreshness.NeedsRefresh(profile.ContactFetchedAtUtc, now, interval);
            var stalePeriod = NeedsPeriod(profile, scope) &&
                StudentCacheFreshness.NeedsRefresh(profile.PeriodFetchedAtUtc, now, interval);
            var recentFailure = new[] { profile.DealLastFailureAtUtc, NeedsContact(profile, scope) ? profile.ContactLastFailureAtUtc : null,
                NeedsPeriod(profile, scope) ? profile.PeriodLastFailureAtUtc : null }
                .Any(failure => failure is { } at && at <= now && now - at < FailureBackoff);
            if ((staleDeal || staleContact || stalePeriod) && !recentFailure) refresh.Add(id);
        }
        if (scheduleRefresh && missing.Length == 0 && (missingOwners.Count > 0 || refresh.Count > 0))
        {
            var sweep = await repository.ReadLatestWorkAsync("sweep", ["all"], cancellationToken);
            if (sweep.TryGetValue("all", out var activeSweep) &&
                activeSweep.State is StudentCacheWorkState.Pending or StudentCacheWorkState.Running) bulkSignal = true;
        }
        if (missingOwners.Count > SweepThreshold && bulkSignal != true && scheduleRefresh)
            bulkSignal = await repository.EnqueueAsync("sweep", "all", capacity, now, cancellationToken);
        foreach (var id in missingOwners)
        {
            if (bulkSignal ?? await SignalAsync(id, now, cancellationToken)) pending = true;
            else failed = true;
        }
        refresh = refresh.Distinct().ToList();
        if (bulkSignal != true && refresh.Count > SweepThreshold && scheduleRefresh)
            await repository.EnqueueAsync("sweep", "all", capacity, now, cancellationToken);
        else if (bulkSignal != true && scheduleRefresh)
            foreach (var id in refresh) await SignalAsync(id, now, cancellationToken);
        var hasUsableData = available.Values.Any(profile => profile.DealState == StudentCacheComponentState.Available &&
            (scope != StudentCacheReadScope.Directory || IsListedState(profile.State)));
        var incompletePeriod = available.Values.Any(profile => NeedsPeriod(profile, scope) &&
            profile.PeriodLastFailureAtUtc is { } failure && profile.PeriodFetchedAtUtc is { } fetched && failure > fetched &&
            profile.PeriodFailureCategory == "invalid_response");
        return new(available, pending, !pending && (failed || incompletePeriod) && hasUsableData, !pending && failed && !hasUsableData,
            StudentCacheFreshness.OldestAffected(usedData, now), owners);
    }

    public async Task<StudentCacheOwnerResult> ReadOwnerAsync(Guid accountId, CancellationToken cancellationToken)
    {
        if (accountId == Guid.Empty) throw new ArgumentException("La cuenta es obligatoria.", nameof(accountId));
        var now = clock.GetUtcNow();
        var lookup = await repository.FindOwnerLookupAsync(accountId, cancellationToken);
        var fresh = lookup?.IsFresh(now, interval) == true;
        if (fresh && lookup!.Outcome is OwnerLookupOutcome.NotFound or OwnerLookupOutcome.Ambiguous)
            return new(StudentCacheLoadState.Unavailable, null, null);

        StudentCrmOwnerCacheRecord? owner = null;
        if (lookup?.Outcome == OwnerLookupOutcome.Found && lookup.OwnerId is { } ownerId)
            owner = await repository.FindOwnerAsync(ownerId, cancellationToken);
        if (owner is { State: StudentCacheComponentState.Available, FetchedAtUtc: not null })
        {
            var target = await repository.FindOwnerLookupTargetAsync(accountId, cancellationToken);
            if (target is null) return new(StudentCacheLoadState.Unavailable, null, null);
            if (target.LookupGeneration != lookup!.LookupGeneration || string.IsNullOrWhiteSpace(owner.Email) ||
                !string.Equals(target.Email.Trim(), owner.Email.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                var queued = await repository.EnqueueAsync("owner-lookup", Key(accountId), capacity, now, cancellationToken);
                return new(queued ? StudentCacheLoadState.Pending : StudentCacheLoadState.Unavailable, null, null);
            }
            if ((!fresh || StudentCacheFreshness.NeedsRefresh(owner.FetchedAtUtc, now, interval)) &&
                (lookup?.NextRetryAtUtc is null || lookup.NextRetryAtUtc <= now))
                await repository.EnqueueAsync("owner-lookup", Key(accountId), capacity, now, cancellationToken);
            var oldest = StudentCacheFreshness.OldestAffected(
                [new(lookup?.LookupAtUtc, lookup?.LastFailureAtUtc, lookup?.FailureCategory),
                 new(owner.FetchedAtUtc, owner.LastFailureAtUtc, owner.FailureCategory)], now);
            return new(StudentCacheLoadState.Available, owner, oldest);
        }
        if (lookup?.NextRetryAtUtc > now) return new(StudentCacheLoadState.Unavailable, null, null);
        var work = await repository.ReadLatestWorkAsync("owner-lookup", [Key(accountId)], cancellationToken);
        if (work.TryGetValue(Key(accountId), out var previous))
        {
            if (previous.State is StudentCacheWorkState.Pending or StudentCacheWorkState.Running)
                return new(StudentCacheLoadState.Pending, null, null);
            if (previous.State is StudentCacheWorkState.Failed or StudentCacheWorkState.Partial &&
                previous.FinishedAtUtc is { } finished && finished <= now && now - finished < FailureBackoff)
                return new(StudentCacheLoadState.Unavailable, null, null);
        }
        var accepted = await repository.EnqueueAsync("owner-lookup", Key(accountId), capacity, now, cancellationToken);
        return new(accepted ? StudentCacheLoadState.Pending : StudentCacheLoadState.Unavailable, null, null);
    }

    private static bool Usable(StudentCrmCacheRecord profile, StudentCacheReadScope scope) =>
        profile.DealFetchedAtUtc is not null &&
        ((profile.DealState == StudentCacheComponentState.Excluded &&
          (scope is not (StudentCacheReadScope.Report or StudentCacheReadScope.IndividualResults) || profile.Archived != false || !string.IsNullOrWhiteSpace(profile.Pipeline))) ||
         (profile.DealState == StudentCacheComponentState.Available &&
          (scope is not (StudentCacheReadScope.Report or StudentCacheReadScope.IndividualResults) || IsListedState(profile.State)) &&
          (!NeedsPeriod(profile, scope) || (profile.PeriodRead && profile.PeriodFetchedAtUtc is not null)) &&
          (!NeedsContact(profile, scope) ||
             (profile.ContactState == StudentCacheComponentState.Available && profile.ContactFetchedAtUtc is not null))));

    private static bool NeedsPeriod(StudentCrmCacheRecord profile, StudentCacheReadScope scope) =>
        profile.DealState == StudentCacheComponentState.Available &&
        (scope == StudentCacheReadScope.Report && profile.State == "Activo" ||
         scope == StudentCacheReadScope.IndividualResults && IsListedState(profile.State));

    private static bool NeedsContact(StudentCrmCacheRecord profile, StudentCacheReadScope scope) =>
        profile.DealState == StudentCacheComponentState.Available && scope != StudentCacheReadScope.Authorization &&
        (scope switch
        {
            StudentCacheReadScope.Directory => IsListedState(profile.State),
            StudentCacheReadScope.ActiveDirectory => profile.State == "Activo",
            StudentCacheReadScope.Report => false,
            StudentCacheReadScope.IndividualResults => IsListedState(profile.State),
            _ => true
        });

    private static bool NeedsOwner(StudentCrmCacheRecord profile, StudentCacheReadScope scope) =>
        profile.DealState == StudentCacheComponentState.Available && (scope switch
        {
            StudentCacheReadScope.Directory => IsListedState(profile.State),
            StudentCacheReadScope.ActiveDirectory => profile.State == "Activo",
            StudentCacheReadScope.Contact => false,
            StudentCacheReadScope.Report => profile.State == "Activo",
            StudentCacheReadScope.IndividualResults => IsListedState(profile.State),
            _ => true
        });

    private static bool IsListedState(string? state) => state is "Activo" or "Egresado" or "Excluido" or "Retiro voluntario";

    private static bool CanRetry(StudentCacheRefreshRequest work, DateTimeOffset now) =>
        work.State is StudentCacheWorkState.Completed or StudentCacheWorkState.Partial or StudentCacheWorkState.Failed &&
        work.FinishedAtUtc is { } finished && finished <= now && now - finished >= FailureBackoff;

    private async Task<bool> SignalAsync(Guid id, DateTimeOffset now, CancellationToken cancellationToken) =>
        await repository.EnqueueAsync("student", Key(id), capacity, now, cancellationToken) ||
        await repository.EnqueueAsync("sweep", "all", capacity, now, cancellationToken);

    private static string Key(Guid id) => id.ToString("D");
}
