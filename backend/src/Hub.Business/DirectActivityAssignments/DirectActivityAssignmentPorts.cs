using Hub.Business.Activities;

namespace Hub.Business.DirectActivityAssignments;

/// <summary>Configuración privada que solo el servidor usa para capturar snapshots.</summary>
public sealed record DirectCatalogActivity(ActivityDetail Detail, string CatalogVersion, string? PresentationLabel);
public sealed record DirectCatalogSnapshot(IReadOnlyList<DirectCatalogActivity> Activities, string Revision);
public sealed record DirectAssignmentUnit(Guid UnitId, string Kind, Guid TypeId, Guid? ActivityId, int Position, string Name);
public sealed record DirectExistingAssignment(Guid AssignmentId, Guid ActivityId, Guid TypeId, Guid? UnitId);
public sealed record DirectAssignmentState(Guid StudentId, string ContextRevision, DirectCurrentRoute? CurrentRoute,
    IReadOnlyList<DirectAssignmentUnit> Units, IReadOnlyList<DirectExistingAssignment> Assignments, IReadOnlySet<Guid> Exclusions);
public sealed record DirectStateRead(string? Code, DirectAssignmentState? State, string? DisplayName = null,
    DirectCacheNotice? CacheNotice = null);

public interface IDirectActivityAssignmentCatalog
{
    Task<DirectCatalogSnapshot> ReadAsync(CancellationToken token);
    Task<DirectCatalogPage> FindPageAsync(string? search, int page, string? expectedCatalogRevision, CancellationToken token);
}
public interface IDirectActivityAssignmentStateReader
{
    Task<DirectStateRead> ReadAsync(Guid actorId, Guid studentId, CancellationToken token);
}
public interface IDirectActivityAssignmentWriter
{
    Task<DirectConfirmationResult> ConfirmAsync(Guid actorId, Guid studentId, DirectSingleConfirmationInput input, CancellationToken token);
}
public interface IDirectActivityAssignmentSessionContext { Guid? SessionId { get; } }
public interface IDirectActivityAssignmentSessionValidator
{
    Task<bool> IsValidAsync(Guid actorId, CancellationToken token);
}
