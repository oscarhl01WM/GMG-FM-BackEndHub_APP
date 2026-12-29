using System.Data;
using Hub.Business.Students;
using Hub.Models.Students;
using Hub.Repositories.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Hub.Repositories.Students;

/// <summary>Persistencia compartida para lecturas y publicaciones de la caché CRM.</summary>
public sealed class StudentCacheRepository(HubDbContext db) : IStudentCacheRepository
{
    public const string LeaseResource = "student-crm-cache";
    private const string ThrottleResource = "student-crm-throttle";

    public async Task<IReadOnlyDictionary<Guid, StudentCrmCacheRecord>> ReadProfilesAsync(
        IReadOnlyList<Guid> studentIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(studentIds);
        if (studentIds.Count == 0) return new Dictionary<Guid, StudentCrmCacheRecord>();
        var ids = studentIds.Distinct().ToArray();
        var rows = await (from student in db.Students.AsNoTracking()
                          join cache in db.StudentCrmCache.AsNoTracking() on student.Id equals cache.StudentId
                          where ids.Contains(student.Id)
                          select new { Student = student, Cache = cache }).ToListAsync(cancellationToken);
        // SQL Server puede equiparar espacios finales incluso con collation binaria.
        return rows.Where(row => row.Cache.Matches(row.Student))
            .ToDictionary(row => row.Student.Id, row => row.Cache);
    }

    public async Task<StudentCrmOwnerCacheRecord?> FindOwnerAsync(string ownerId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        if (ownerId.Length > 450) return null;
        var owner = await db.StudentCrmOwners.AsNoTracking()
            .SingleOrDefaultAsync(item => item.OwnerId == ownerId, cancellationToken);
        return owner is not null && string.Equals(owner.OwnerId, ownerId, StringComparison.Ordinal) ? owner : null;
    }

    public async Task<IReadOnlyDictionary<string, StudentCrmOwnerCacheRecord>> ReadOwnersAsync(
        IReadOnlyList<string> ownerIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ownerIds);
        var requested = ownerIds.Where(id => !string.IsNullOrWhiteSpace(id) && id.Length <= 450).ToHashSet(StringComparer.Ordinal);
        if (requested.Count == 0) return new Dictionary<string, StudentCrmOwnerCacheRecord>(StringComparer.Ordinal);
        var keys = requested.ToArray();
        var rows = await db.StudentCrmOwners.AsNoTracking().Where(owner => keys.Contains(owner.OwnerId)).ToListAsync(cancellationToken);
        return rows.Where(owner => requested.Contains(owner.OwnerId)).ToDictionary(owner => owner.OwnerId, StringComparer.Ordinal);
    }

    public Task<StudentCrmOwnerLookupRecord?> FindOwnerLookupAsync(Guid accountId, CancellationToken cancellationToken) =>
        db.StudentCrmOwnerLookups.AsNoTracking().SingleOrDefaultAsync(item => item.AccountId == accountId, cancellationToken);

    public async Task<StudentOwnerLookupTarget?> FindOwnerLookupTargetAsync(Guid accountId, CancellationToken cancellationToken)
    {
        var account = await db.Accounts.AsNoTracking().SingleOrDefaultAsync(item => item.Id == accountId, cancellationToken);
        if (account is null || !account.CanSignIn() || account.MustChangePassword) return null;
        var generation = await db.StudentCrmOwnerLookups.AsNoTracking().Where(item => item.AccountId == accountId)
            .Select(item => (long?)item.LookupGeneration).SingleOrDefaultAsync(cancellationToken) ?? 0;
        return new(accountId, account.Email, generation);
    }

    public Task<bool> PublishOwnerLookupAsync(StudentOwnerLookupTarget target, StudentCrmOwnerLookupResult result,
        Guid holder, long leaseGeneration, CancellationToken cancellationToken, Guid? workId = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(target.Email);
        ArgumentNullException.ThrowIfNull(result);
        if (result.Outcome is not (OwnerLookupOutcome.Found or OwnerLookupOutcome.NotFound or OwnerLookupOutcome.Ambiguous) ||
            (result.Outcome == OwnerLookupOutcome.Found) != (result.Owner is not null)) return Task.FromResult(false);
        if (result.Owner is { } owner && (string.IsNullOrWhiteSpace(owner.Id) || owner.Id.Length > 450 ||
            string.IsNullOrWhiteSpace(owner.Email) || owner.Email.Length > 320 ||
            !string.Equals(owner.Email.Trim(), target.Email.Trim(), StringComparison.OrdinalIgnoreCase))) return Task.FromResult(false);
        return ChangeOwnerLookupAsync(target, result, null, TimeSpan.Zero, holder, leaseGeneration, cancellationToken, workId);
    }

    public Task<bool> PublishOwnerLookupFailureAsync(StudentOwnerLookupTarget target, string category, TimeSpan backoff,
        Guid holder, long leaseGeneration, CancellationToken cancellationToken, Guid? workId = null)
    {
        if (category is not ("unavailable" or "rate_limited" or "invalid_response") || backoff <= TimeSpan.Zero || backoff > TimeSpan.FromDays(1))
            return Task.FromResult(false);
        return ChangeOwnerLookupAsync(target, null, category, backoff, holder, leaseGeneration, cancellationToken, workId);
    }

    private async Task<bool> ChangeOwnerLookupAsync(StudentOwnerLookupTarget target, StudentCrmOwnerLookupResult? result,
        string? failure, TimeSpan backoff, Guid holder, long leaseGeneration, CancellationToken cancellationToken, Guid? workId)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(target.Email);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var lease = await LockLeaseAsync(cancellationToken);
        var now = await ReadDatabaseTimeAsync(cancellationToken);
        if (!HasLease(lease, holder, leaseGeneration, now)) return false;
        var account = await db.Accounts.FromSqlInterpolated(
            $"SELECT * FROM [APP_USER] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {target.AccountId}")
            .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (account is null || !account.CanSignIn() || account.MustChangePassword || !string.Equals(account.Email, target.Email, StringComparison.Ordinal)) return false;
        var lookup = await db.StudentCrmOwnerLookups.SingleOrDefaultAsync(item => item.AccountId == target.AccountId, cancellationToken);
        if ((lookup?.LookupGeneration ?? 0) != target.LookupGeneration)
        {
            if (lookup is not null) db.Entry(lookup).State = EntityState.Detached;
            return false;
        }
        var work = workId is null ? null : await LockWorkAsync(workId.Value, cancellationToken);
        if (workId is not null && (work is null || work.State != StudentCacheWorkState.Running || work.LeaseGeneration != leaseGeneration))
        {
            if (lookup is not null) db.Entry(lookup).State = EntityState.Detached;
            if (work is not null) db.Entry(work).State = EntityState.Detached;
            return false;
        }
        StudentCrmOwnerCacheRecord? owner = null;
        try
        {
            if (lookup is null)
            {
                lookup = new StudentCrmOwnerLookupRecord(target.AccountId);
                db.StudentCrmOwnerLookups.Add(lookup);
            }
            if (result?.Owner is { } source)
            {
                owner = await db.StudentCrmOwners.SingleOrDefaultAsync(item => item.OwnerId == source.Id, cancellationToken);
                if (owner is not null && !string.Equals(owner.OwnerId, source.Id, StringComparison.Ordinal)) return false;
                if (owner is null)
                {
                    owner = new StudentCrmOwnerCacheRecord { OwnerId = source.Id };
                    db.StudentCrmOwners.Add(owner);
                }
                if (owner.FetchedAtUtc is null || owner.FetchedAtUtc <= now)
                {
                    owner.Name = source.Name;
                    owner.Email = source.Email;
                    owner.Active = source.Active;
                    owner.FetchedAtUtc = now;
                    owner.State = StudentCacheComponentState.Available;
                    owner.LastFailureAtUtc = null;
                    owner.FailureCategory = null;
                }
            }
            if (result is not null) lookup.RecordSuccess(result.Outcome, result.Owner?.Id, now);
            else lookup.RecordFailure(failure!, now, now.Add(backoff));
            if (work is not null && work.LastProcessedTargetId != target.AccountId)
            {
                var succeeded = result is not null;
                work.RecordBatch(succeeded ? 1 : 0, succeeded ? 0 : 1, target.AccountId);
            }
            await db.SaveChangesAsync(cancellationToken);
            if (!HasLease(lease, holder, leaseGeneration, await ReadDatabaseTimeAsync(cancellationToken))) return false;
            await transaction.CommitAsync(cancellationToken);
            return true;
        }
        finally
        {
            if (lookup is not null) db.Entry(lookup).State = EntityState.Detached;
            if (owner is not null) db.Entry(owner).State = EntityState.Detached;
            if (work is not null) db.Entry(work).State = EntityState.Detached;
        }
    }

    public async Task<IReadOnlyDictionary<string, StudentCacheRefreshRequest>> ReadLatestWorkAsync(string kind,
        IReadOnlyList<string> keys, CancellationToken cancellationToken)
    {
        if (keys.Count == 0) return new Dictionary<string, StudentCacheRefreshRequest>(StringComparer.Ordinal);
        var requested = keys.ToHashSet(StringComparer.Ordinal);
        var rows = await db.StudentCacheRefreshRequests.AsNoTracking().Where(item => item.Kind == kind && keys.Contains(item.DeduplicationKey))
            .GroupBy(item => item.DeduplicationKey)
            .Select(group => group.OrderBy(item => item.State == StudentCacheWorkState.Pending || item.State == StudentCacheWorkState.Running ? 0 : 1)
                .ThenByDescending(item => item.RequestedAtUtc).ThenByDescending(item => item.Id).First())
            .ToListAsync(cancellationToken);
        return rows.Where(item => string.Equals(item.Kind, kind, StringComparison.Ordinal) && requested.Contains(item.DeduplicationKey))
            .GroupBy(item => item.DeduplicationKey, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
    }

    public async Task<bool> EnqueueAsync(string kind, string key, int capacity, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (kind.Length > 32 || key.Length > 400 || capacity < 1) return false;
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            var active = db.StudentCacheRefreshRequests.Where(item =>
                item.State == StudentCacheWorkState.Pending || item.State == StudentCacheWorkState.Running);
            if (await active.AnyAsync(item => item.Kind == kind && item.DeduplicationKey == key, cancellationToken))
            {
                await transaction.CommitAsync(cancellationToken);
                return true;
            }
            if (await active.CountAsync(cancellationToken) >= capacity) return false;
            // El orden durable usa el reloj compartido de SQL, no el de la instancia solicitante.
            var request = new StudentCacheRefreshRequest(Guid.NewGuid(), kind, key, await ReadDatabaseTimeAsync(cancellationToken));
            try
            {
                db.StudentCacheRefreshRequests.Add(request);
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return true;
            }
            finally { db.Entry(request).State = EntityState.Detached; }
        }
        catch (DbUpdateException error) when (error.InnerException is SqlException { Number: 2601 or 2627 })
        {
            var duplicate = await db.StudentCacheRefreshRequests.AsNoTracking().FirstOrDefaultAsync(item =>
                (item.State == StudentCacheWorkState.Pending || item.State == StudentCacheWorkState.Running) &&
                item.Kind == kind && item.DeduplicationKey == key, cancellationToken);
            return duplicate is not null && string.Equals(duplicate.Kind, kind, StringComparison.Ordinal) &&
                string.Equals(duplicate.DeduplicationKey, key, StringComparison.Ordinal);
        }
    }

    public async Task<bool> PublishProfileAsync(StudentCrmCacheRecord snapshot, Guid leaseHolder,
        long leaseGeneration, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (leaseHolder == Guid.Empty || leaseGeneration <= 0) return false;
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var lease = await db.StudentCacheLeases.FromSqlInterpolated(
            $"SELECT * FROM [STUDENT_CACHE_LEASE] WITH (UPDLOCK, HOLDLOCK) WHERE [Resource] = {LeaseResource}")
            .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        var now = await ReadDatabaseTimeAsync(cancellationToken);
        if (lease is null || lease.HolderId != leaseHolder || lease.Generation != leaseGeneration || lease.ExpiresAtUtc <= now)
            return false;

        var student = await db.Students.FromSqlInterpolated(
            $"SELECT * FROM [STUDENT] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {snapshot.StudentId}")
            .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (student is null || !snapshot.Matches(student)) return false;

        var current = await db.StudentCrmCache.SingleOrDefaultAsync(item => item.StudentId == snapshot.StudentId, cancellationToken);
        if (current is not null && current.Matches(student) && !snapshot.DoesNotRegressFrom(current))
        {
            db.Entry(current).State = EntityState.Detached;
            return false;
        }
        if (current is null) db.StudentCrmCache.Add(snapshot);
        else db.Entry(current).CurrentValues.SetValues(snapshot);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            if (lease.ExpiresAtUtc <= await ReadDatabaseTimeAsync(cancellationToken)) return false;
            await transaction.CommitAsync(cancellationToken);
            return true;
        }
        finally
        {
            db.Entry(current ?? snapshot).State = EntityState.Detached;
        }
    }

    public async Task<bool> PublishOwnerAsync(StudentCrmOwnerCacheRecord snapshot, Guid leaseHolder,
        long leaseGeneration, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (string.IsNullOrWhiteSpace(snapshot.OwnerId) || snapshot.OwnerId.Length > 450 || snapshot.Email?.Length > 320) return false;
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var lease = await LockLeaseAsync(cancellationToken);
        var now = await ReadDatabaseTimeAsync(cancellationToken);
        if (!HasLease(lease, leaseHolder, leaseGeneration, now)) return false;
        var current = await db.StudentCrmOwners.SingleOrDefaultAsync(item => item.OwnerId == snapshot.OwnerId, cancellationToken);
        if (current is not null && (!string.Equals(current.OwnerId, snapshot.OwnerId, StringComparison.Ordinal) ||
            (current.FetchedAtUtc is { } fetched && (snapshot.FetchedAtUtc is null || snapshot.FetchedAtUtc < fetched ||
             (snapshot.FetchedAtUtc == fetched && (snapshot.Name != current.Name || snapshot.Email != current.Email ||
              snapshot.Active != current.Active || snapshot.State != current.State))))))
        {
            db.Entry(current).State = EntityState.Detached;
            return false;
        }
        if (current is null) db.StudentCrmOwners.Add(snapshot);
        else db.Entry(current).CurrentValues.SetValues(snapshot);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            if (!HasLease(lease, leaseHolder, leaseGeneration, await ReadDatabaseTimeAsync(cancellationToken))) return false;
            await transaction.CommitAsync(cancellationToken);
            return true;
        }
        finally { db.Entry(current ?? snapshot).State = EntityState.Detached; }
    }

    public async Task<StudentCacheBatchResult?> PublishWorkBatchAsync(Guid workId, IReadOnlyList<StudentCacheBatchEntry> items,
        Guid holder, long leaseGeneration, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count is < 1 or > 100 || items.Select(item => item.Profile.StudentId).Distinct().Count() != items.Count)
            throw new ArgumentException("El lote no es válido.", nameof(items));
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var lease = await LockLeaseAsync(cancellationToken);
        if (!HasLease(lease, holder, leaseGeneration, await ReadDatabaseTimeAsync(cancellationToken))) return null;
        var work = await LockWorkAsync(workId, cancellationToken);
        if (work is null) return null;
        var touched = new List<StudentCrmCacheRecord>();
        try
        {
            if (work.State != StudentCacheWorkState.Running || work.LeaseGeneration != leaseGeneration ||
                (work.Kind != "sweep" && (work.Kind != "student" || items.Count != 1 ||
                 !string.Equals(work.DeduplicationKey, items[0].Profile.StudentId.ToString("D"), StringComparison.Ordinal)))) return null;
            if (work.LastProcessedTargetId is { } previous && items.Any(item => item.Profile.StudentId == previous)) return null;
            var ids = items.Select(item => item.Profile.StudentId).ToArray();
            var students = await db.Students.FromSqlRaw("SELECT * FROM [STUDENT] WITH (UPDLOCK, HOLDLOCK)")
                .AsNoTracking().Where(item => ids.Contains(item.Id)).ToDictionaryAsync(item => item.Id, cancellationToken);
            var existing = await db.StudentCrmCache.Where(item => ids.Contains(item.StudentId))
                .ToDictionaryAsync(item => item.StudentId, cancellationToken);
            touched.AddRange(existing.Values);
            var succeeded = 0;
            var failed = 0;
            foreach (var item in items)
            {
                var snapshot = item.Profile;
                if (!students.TryGetValue(snapshot.StudentId, out var student) || !snapshot.Matches(student)) { failed++; continue; }
                if (existing.TryGetValue(snapshot.StudentId, out var current))
                {
                    if (current.Matches(student) && !snapshot.DoesNotRegressFrom(current)) { failed++; continue; }
                    db.Entry(current).CurrentValues.SetValues(snapshot);
                }
                else { db.StudentCrmCache.Add(snapshot); touched.Add(snapshot); }
                if (item.SourceSucceeded) succeeded++; else failed++;
            }
            work.RecordBatch(succeeded, failed, items[^1].Profile.StudentId);
            await db.SaveChangesAsync(cancellationToken);
            if (!HasLease(lease, holder, leaseGeneration, await ReadDatabaseTimeAsync(cancellationToken))) return null;
            await transaction.CommitAsync(cancellationToken);
            return new(succeeded, failed);
        }
        finally
        {
            db.Entry(work).State = EntityState.Detached;
            foreach (var profile in touched) db.Entry(profile).State = EntityState.Detached;
        }
    }

    public async Task<bool> RecordWorkTargetAsync(Guid workId, Guid targetId, bool succeeded, Guid holder,
        long leaseGeneration, CancellationToken cancellationToken)
    {
        if (targetId == Guid.Empty) return false;
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var lease = await LockLeaseAsync(cancellationToken);
        if (!HasLease(lease, holder, leaseGeneration, await ReadDatabaseTimeAsync(cancellationToken))) return false;
        var work = await LockWorkAsync(workId, cancellationToken);
        if (work is null) return false;
        try
        {
            if (work.State != StudentCacheWorkState.Running || work.LeaseGeneration != leaseGeneration) return false;
            if (work.LastProcessedTargetId != targetId) work.RecordBatch(succeeded ? 1 : 0, succeeded ? 0 : 1, targetId);
            await db.SaveChangesAsync(cancellationToken);
            if (!HasLease(lease, holder, leaseGeneration, await ReadDatabaseTimeAsync(cancellationToken))) return false;
            await transaction.CommitAsync(cancellationToken);
            return true;
        }
        finally { db.Entry(work).State = EntityState.Detached; }
    }

    public Task<StudentCacheLeaseToken?> AcquireLeaseAsync(Guid holder, TimeSpan duration, CancellationToken cancellationToken) =>
        ChangeLeaseAsync(holder, null, duration, cancellationToken);

    public Task<StudentCacheLeaseToken?> RenewLeaseAsync(Guid holder, long generation, TimeSpan duration,
        CancellationToken cancellationToken) => ChangeLeaseAsync(holder, generation, duration, cancellationToken);

    public async Task<bool> ReleaseLeaseAsync(Guid holder, long generation, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var lease = await db.StudentCacheLeases.FromSqlInterpolated(
            $"SELECT * FROM [STUDENT_CACHE_LEASE] WITH (UPDLOCK, HOLDLOCK) WHERE [Resource] = {LeaseResource}")
            .SingleOrDefaultAsync(cancellationToken);
        if (lease is null) return false;
        try
        {
            if (!lease.TryRelease(holder, generation, await ReadDatabaseTimeAsync(cancellationToken))) return false;
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return true;
        }
        finally { db.Entry(lease).State = EntityState.Detached; }
    }

    public async Task DeferCrmRequestsAsync(TimeSpan duration, CancellationToken cancellationToken)
    {
        if (duration < TimeSpan.Zero) duration = TimeSpan.Zero;
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var now = await ReadDatabaseTimeAsync(cancellationToken);
        var until = duration > DateTimeOffset.MaxValue - now ? DateTimeOffset.MaxValue : now.Add(duration);
        var throttle = await db.StudentCacheSchedules.FromSqlInterpolated(
            $"SELECT * FROM [STUDENT_CACHE_SCHEDULE] WITH (UPDLOCK, HOLDLOCK) WHERE [Resource] = {ThrottleResource}")
            .SingleOrDefaultAsync(cancellationToken);
        if (throttle is null)
        {
            throttle = new StudentCacheSchedule { Resource = ThrottleResource, IntervalHours = 1, NextScheduledAtUtc = until };
            db.StudentCacheSchedules.Add(throttle);
        }
        else if (until > throttle.NextScheduledAtUtc) throttle.NextScheduledAtUtc = until;
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        finally { db.Entry(throttle).State = EntityState.Detached; }
    }

    public async Task<StudentCacheScheduleResult> ScheduleDueAsync(Guid holder, long generation, int initialIntervalHours,
        int capacity, CancellationToken cancellationToken)
    {
        if (initialIntervalHours is < 1 or > 8) throw new ArgumentOutOfRangeException(nameof(initialIntervalHours));
        if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var lease = await db.StudentCacheLeases.FromSqlInterpolated(
            $"SELECT * FROM [STUDENT_CACHE_LEASE] WITH (UPDLOCK, HOLDLOCK) WHERE [Resource] = {LeaseResource}")
            .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        var now = await ReadDatabaseTimeAsync(cancellationToken);
        if (lease is null || lease.HolderId != holder || lease.Generation != generation || lease.ExpiresAtUtc <= now)
            return StudentCacheScheduleResult.LeaseLost;

        var schedule = await db.StudentCacheSchedules.SingleOrDefaultAsync(x => x.Resource == LeaseResource, cancellationToken);
        if (schedule is null)
        {
            schedule = new StudentCacheSchedule { Resource = LeaseResource, IntervalHours = initialIntervalHours, NextScheduledAtUtc = now };
            db.StudentCacheSchedules.Add(schedule);
        }
        StudentCacheRefreshRequest? request = null;
        try
        {
            var decision = StudentCacheScheduler.Evaluate(schedule.NextScheduledAtUtc, schedule.IntervalHours, now);
            if (!decision.Due) return StudentCacheScheduleResult.NotDue;
            var active = db.StudentCacheRefreshRequests.Where(x =>
                x.State == StudentCacheWorkState.Pending || x.State == StudentCacheWorkState.Running);
            var exists = await active.AnyAsync(x => x.Kind == "sweep" && x.DeduplicationKey == "all", cancellationToken);
            if (!exists && await active.CountAsync(cancellationToken) >= capacity) return StudentCacheScheduleResult.CapacityExceeded;
            if (!exists)
            {
                request = new StudentCacheRefreshRequest(Guid.NewGuid(), "sweep", "all", now);
                db.StudentCacheRefreshRequests.Add(request);
            }
            schedule.NextScheduledAtUtc = decision.NextScheduledAtUtc;
            await db.SaveChangesAsync(cancellationToken);
            if (lease.ExpiresAtUtc <= await ReadDatabaseTimeAsync(cancellationToken)) return StudentCacheScheduleResult.LeaseLost;
            await transaction.CommitAsync(cancellationToken);
            return exists ? StudentCacheScheduleResult.Coalesced : StudentCacheScheduleResult.Enqueued;
        }
        finally
        {
            db.Entry(schedule).State = EntityState.Detached;
            if (request is not null) db.Entry(request).State = EntityState.Detached;
        }
    }

    public async Task<StudentCacheRefreshRequest?> ClaimWorkAsync(Guid holder, long generation, int maxAttempts,
        CancellationToken cancellationToken)
    {
        if (maxAttempts < 1) throw new ArgumentOutOfRangeException(nameof(maxAttempts));
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var lease = await LockLeaseAsync(cancellationToken);
        var now = await ReadDatabaseTimeAsync(cancellationToken);
        if (!HasLease(lease, holder, generation, now)) return null;
        var work = await db.StudentCacheRefreshRequests.Where(item =>
                (item.State == StudentCacheWorkState.Pending ||
                 (item.State == StudentCacheWorkState.Running && item.LeaseGeneration < generation)) &&
                (item.NextAttemptAtUtc == null || item.NextAttemptAtUtc <= now))
            .OrderBy(item => item.RequestedAtUtc).ThenBy(item => item.Id).FirstOrDefaultAsync(cancellationToken);
        if (work is null) return null;
        try
        {
            var started = work.TryStart(generation, now, maxAttempts);
            await db.SaveChangesAsync(cancellationToken);
            if (!HasLease(lease, holder, generation, await ReadDatabaseTimeAsync(cancellationToken))) return null;
            await transaction.CommitAsync(cancellationToken);
            return started ? work : null;
        }
        finally { db.Entry(work).State = EntityState.Detached; }
    }

    public async Task<bool> CompleteWorkAsync(StudentCacheRefreshRequest work, Guid holder, long generation,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (work.LeaseGeneration != generation || work.State is not (StudentCacheWorkState.Completed or StudentCacheWorkState.Partial or StudentCacheWorkState.Failed) ||
            work.ProcessedCount != work.SucceededCount + work.FailedCount) return false;
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var lease = await LockLeaseAsync(cancellationToken);
        var now = await ReadDatabaseTimeAsync(cancellationToken);
        if (!HasLease(lease, holder, generation, now)) return false;
        var current = await db.StudentCacheRefreshRequests.SingleOrDefaultAsync(item => item.Id == work.Id, cancellationToken);
        if (current is null) return false;
        try
        {
            if (current.State != StudentCacheWorkState.Running || current.LeaseGeneration != generation) return false;
            var allProcessed = work.State == StudentCacheWorkState.Completed || work.OutcomeCategory == "source_unavailable";
            var hadError = work.State != StudentCacheWorkState.Completed && work.OutcomeCategory != "source_unavailable";
            current.OutcomeCategory = work.OutcomeCategory;
            current.Finish(allProcessed, hadError, work.FinishedAtUtc ?? now);
            await db.SaveChangesAsync(cancellationToken);
            if (!HasLease(lease, holder, generation, await ReadDatabaseTimeAsync(cancellationToken))) return false;
            await transaction.CommitAsync(cancellationToken);
            work.ApplyPersistedCompletion(current);
            return true;
        }
        finally { db.Entry(current).State = EntityState.Detached; }
    }

    private Task<StudentCacheLease?> LockLeaseAsync(CancellationToken cancellationToken) =>
        db.StudentCacheLeases.FromSqlInterpolated(
            $"SELECT * FROM [STUDENT_CACHE_LEASE] WITH (UPDLOCK, HOLDLOCK) WHERE [Resource] = {LeaseResource}")
            .AsNoTracking().SingleOrDefaultAsync(cancellationToken);

    private Task<StudentCacheRefreshRequest?> LockWorkAsync(Guid workId, CancellationToken cancellationToken) =>
        db.StudentCacheRefreshRequests.FromSqlInterpolated(
            $"SELECT * FROM [STUDENT_CACHE_REFRESH_REQUEST] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {workId}")
            .SingleOrDefaultAsync(cancellationToken);

    private static bool HasLease(StudentCacheLease? lease, Guid holder, long generation, DateTimeOffset now) =>
        lease is not null && holder != Guid.Empty && generation > 0 && lease.HolderId == holder &&
        lease.Generation == generation && lease.ExpiresAtUtc > now;

    private async Task<StudentCacheLeaseToken?> ChangeLeaseAsync(Guid holder, long? generation, TimeSpan duration,
        CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var lease = await db.StudentCacheLeases.FromSqlInterpolated(
            $"SELECT * FROM [STUDENT_CACHE_LEASE] WITH (UPDLOCK, HOLDLOCK) WHERE [Resource] = {LeaseResource}")
            .SingleOrDefaultAsync(cancellationToken);
        if (lease is null && generation is not null) return null;
        if (lease is null)
        {
            lease = new StudentCacheLease { Resource = LeaseResource };
            db.StudentCacheLeases.Add(lease);
        }
        try
        {
            var now = await ReadDatabaseTimeAsync(cancellationToken);
            if (generation is null)
            {
                var blockedUntil = await db.StudentCacheSchedules.AsNoTracking().Where(item => item.Resource == ThrottleResource)
                    .Select(item => (DateTimeOffset?)item.NextScheduledAtUtc).SingleOrDefaultAsync(cancellationToken);
                if (blockedUntil > now) return null;
            }
            var changed = generation is null
                ? lease.TryAcquire(holder, now, duration)
                : lease.TryRenew(holder, generation.Value, now, duration);
            if (!changed) return null;
            await db.SaveChangesAsync(cancellationToken);
            if (lease.ExpiresAtUtc <= await ReadDatabaseTimeAsync(cancellationToken)) return null;
            await transaction.CommitAsync(cancellationToken);
            return new(holder, lease.Generation, lease.ExpiresAtUtc);
        }
        finally { db.Entry(lease).State = EntityState.Detached; }
    }

    private async Task<DateTimeOffset> ReadDatabaseTimeAsync(CancellationToken cancellationToken)
    {
        var transaction = db.Database.CurrentTransaction ?? throw new InvalidOperationException("Se requiere una transacción activa.");
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = transaction.GetDbTransaction();
        command.CommandText = "SELECT SYSDATETIMEOFFSET()";
        return ((DateTimeOffset)(await command.ExecuteScalarAsync(cancellationToken)
            ?? throw new InvalidOperationException("No se pudo consultar la hora de la base de datos."))).ToUniversalTime();
    }
}
