using Hub.Models.Students;

namespace Hub.Business.Students;

public sealed record StudentProfile(string? FirstName, string? LastName, string? Identification,
    string? Email, string? Phone, string? Specialty, string? CoordinatorEmail, bool? CoordinatorActive,
    string? CoordinatorName = null, string? CoordinatorId = null);

/// <summary>Identidad de owner de HubSpot disponible únicamente dentro del servidor.</summary>
public sealed record StudentOwner(string Id, string? Name, string? Email);

public sealed record StudentContactProjection(string? FirstName, string? LastName, string? Identification, string? Email, string? Phone);
public sealed record StudentDealProjection(string? State, string? Pipeline, string? TechnicalSpecialty,
    string? Specialty, string? CoordinatorId, bool Archived, string? Period = null, bool PeriodRead = false);
public sealed record StudentCrmBatch<T>(IReadOnlyDictionary<string, T> Values, IReadOnlySet<string> UnresolvedIds);
public sealed record StudentCrmOwnerProjection(string Id, string? Name, string? Email, bool? Active);
public sealed record StudentCrmOwnerLookupResult(OwnerLookupOutcome Outcome, StudentCrmOwnerProjection? Owner);
public sealed record StudentOwnerLookupTarget(Guid AccountId, string Email, long LookupGeneration);
public interface IStudentCrmOwnerReader
{
    Task<StudentCrmOwnerLookupResult> FindCacheOwnerByEmailAsync(string email, CancellationToken cancellationToken);
    Task<StudentCrmOwnerProjection?> FindCacheOwnerByIdAsync(string ownerId, CancellationToken cancellationToken);
}
public interface IStudentCrmBatchReader
{
    Task<StudentCrmBatch<StudentContactProjection>> ReadCacheContactsAsync(IReadOnlyList<string> contactIds, CancellationToken cancellationToken);
    Task<StudentCrmBatch<StudentDealProjection>> ReadCacheDealsAsync(IReadOnlyList<string> dealIds, CancellationToken cancellationToken);
    Task<StudentContactProjection> ReadCacheContactAsync(string contactId, CancellationToken cancellationToken);
    Task<StudentDealProjection?> ReadCacheDealAsync(string dealId, CancellationToken cancellationToken);
}

public interface IStudentOwnerLookup
{
    Task<StudentOwner?> FindByEmailAsync(string email, CancellationToken cancellationToken);
}

public sealed record StudentReference(Guid Id, string HubspotDealId, string HubspotContactId, long AssociationGeneration = 0)
{
    public bool MatchesCache(StudentCrmCacheRecord profile) => profile.StudentId == Id &&
        profile.AssociationGeneration == AssociationGeneration &&
        string.Equals(profile.ContactIdAtFetch, HubspotContactId, StringComparison.Ordinal);
}

/// <summary>Identidades locales necesarias para consulta de estudiantes.</summary>
public interface IStudentDirectoryRepository
{
    Task<IReadOnlyList<StudentReference>> ListAsync(CancellationToken cancellationToken);
    Task<StudentReference?> FindAsync(Guid studentId, CancellationToken cancellationToken);
}

/// <summary>Estado vigente del negocio en CRM; no conserva copias locales.</summary>
public interface IStudentStateReader
{
    Task<string?> ReadStateAsync(string hubspotDealId, CancellationToken cancellationToken);

    async Task<IReadOnlyDictionary<string, string?>> ReadStatesAsync(IReadOnlyList<string> hubspotDealIds,
        CancellationToken cancellationToken)
    {
        var states = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var id in hubspotDealIds.Distinct(StringComparer.Ordinal))
            states[id] = await ReadStateAsync(id, cancellationToken);
        return states;
    }
}

/// <summary>La autorización corresponde al caso de uso, no al proveedor de perfil.</summary>
public interface IStudentProfileReader
{
    Task<StudentProfile> ReadDirectoryAsync(string hubspotDealId, string hubspotContactId,
        CancellationToken cancellationToken);

    /// <summary>Lee los datos mínimos para buscar y seleccionar negocios por nombre o correo.</summary>
    Task<StudentProfile> ReadSelectionAsync(string hubspotDealId, string hubspotContactId,
        CancellationToken cancellationToken) => ReadAsync(hubspotDealId, hubspotContactId, cancellationToken);

    Task<StudentProfile> ReadAsync(string hubspotDealId, string hubspotContactId,
        CancellationToken cancellationToken);
}

/// <summary>La identidad local y la autorización se resuelven por solicitud.</summary>
public interface IStudentIdentityLookup
{
    Task<StudentIdentity?> FindByStudentIdAsync(string studentId, CancellationToken cancellationToken);
}

/// <summary>La implementación debe garantizar atomicidad e idempotencia por negocio.</summary>
public interface IStudentIdentityRepository
{
    Task<StudentIdentity?> FindByDealIdAsync(string hubspotDealId, CancellationToken cancellationToken);

    /// <summary>Crear o cambiar solo el contacto de forma atómica; no escribir si no cambió.</summary>
    Task<StudentSyncOutcome> SynchronizeAsync(StudentIdentity identity, CancellationToken cancellationToken);
}

/// <summary>Acceso compartido a datos CRM y solicitudes de actualización.</summary>
public sealed record StudentCacheLeaseToken(Guid HolderId, long Generation, DateTimeOffset ExpiresAtUtc);
public enum StudentCacheScheduleResult { NotDue, Enqueued, Coalesced, CapacityExceeded, LeaseLost }
public sealed record StudentCacheBatchEntry(StudentCrmCacheRecord Profile, bool SourceSucceeded);
public sealed record StudentCacheBatchResult(int Succeeded, int Failed);

public interface IStudentCacheRepository
{
    Task<IReadOnlyDictionary<Guid, StudentCrmCacheRecord>> ReadProfilesAsync(
        IReadOnlyList<Guid> studentIds, CancellationToken cancellationToken);
    Task<StudentCrmOwnerCacheRecord?> FindOwnerAsync(string ownerId, CancellationToken cancellationToken);
    Task<IReadOnlyDictionary<string, StudentCrmOwnerCacheRecord>> ReadOwnersAsync(IReadOnlyList<string> ownerIds, CancellationToken cancellationToken);
    Task<StudentCrmOwnerLookupRecord?> FindOwnerLookupAsync(Guid accountId, CancellationToken cancellationToken);
    Task<StudentOwnerLookupTarget?> FindOwnerLookupTargetAsync(Guid accountId, CancellationToken cancellationToken);
    Task<bool> PublishOwnerLookupAsync(StudentOwnerLookupTarget target, StudentCrmOwnerLookupResult result,
        Guid holder, long leaseGeneration, CancellationToken cancellationToken, Guid? workId = null);
    Task<bool> PublishOwnerLookupFailureAsync(StudentOwnerLookupTarget target, string category, TimeSpan backoff,
        Guid holder, long leaseGeneration, CancellationToken cancellationToken, Guid? workId = null);
    Task<IReadOnlyDictionary<string, StudentCacheRefreshRequest>> ReadLatestWorkAsync(string kind,
        IReadOnlyList<string> keys, CancellationToken cancellationToken);
    Task<bool> EnqueueAsync(string kind, string key, int capacity, DateTimeOffset now, CancellationToken cancellationToken);
    Task<bool> PublishProfileAsync(StudentCrmCacheRecord snapshot, Guid leaseHolder, long leaseGeneration,
        CancellationToken cancellationToken);
    Task<bool> PublishOwnerAsync(StudentCrmOwnerCacheRecord snapshot, Guid leaseHolder, long leaseGeneration,
        CancellationToken cancellationToken);
    Task<StudentCacheBatchResult?> PublishWorkBatchAsync(Guid workId, IReadOnlyList<StudentCacheBatchEntry> items,
        Guid holder, long leaseGeneration, CancellationToken cancellationToken);
    Task<bool> RecordWorkTargetAsync(Guid workId, Guid targetId, bool succeeded, Guid holder, long leaseGeneration,
        CancellationToken cancellationToken);
    Task<StudentCacheLeaseToken?> AcquireLeaseAsync(Guid holder, TimeSpan duration, CancellationToken cancellationToken);
    Task<StudentCacheLeaseToken?> RenewLeaseAsync(Guid holder, long generation, TimeSpan duration, CancellationToken cancellationToken);
    Task<bool> ReleaseLeaseAsync(Guid holder, long generation, CancellationToken cancellationToken);
    Task DeferCrmRequestsAsync(TimeSpan duration, CancellationToken cancellationToken);
    Task<StudentCacheScheduleResult> ScheduleDueAsync(Guid holder, long generation, int initialIntervalHours,
        int capacity, CancellationToken cancellationToken);
    Task<StudentCacheRefreshRequest?> ClaimWorkAsync(Guid holder, long generation, int maxAttempts, CancellationToken cancellationToken);
    Task<bool> CompleteWorkAsync(StudentCacheRefreshRequest work, Guid holder, long generation, CancellationToken cancellationToken);
}

public enum StudentSyncOutcome
{
    Created,
    ContactUpdated,
    Unchanged,
    Failed
}
