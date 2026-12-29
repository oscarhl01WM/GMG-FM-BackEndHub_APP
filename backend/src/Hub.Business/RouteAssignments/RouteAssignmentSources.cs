using Hub.Business.Authorization;

namespace Hub.Business.RouteAssignments;

/// <summary>Contexto del negocio actual obtenido de fuentes autorizadas, no del cliente.</summary>
public sealed record AssignmentBusinessContext(
    Guid StudentId,
    BusinessLifecycleState State,
    Guid? OwnerAccountId,
    string Revision,
    string? VerifiedOwnerEmail = null,
    bool OwnerLookupUnavailable = false);

/// <summary>Configuración vigente y disponibilidad de una actividad concreta.</summary>
public sealed record AssignmentCatalogActivity(
    Guid ActivityId,
    Guid TypeId,
    bool AvailableForSelection,
    bool HasValidConfiguration,
    string Revision);

/// <summary>Estado de seguimiento externo de una asignación concreta.</summary>
public sealed record ActivityResultStatus(Guid ActivityAssignmentId, bool IsApproved, string Revision);

/// <summary>Asociaciones vigentes de un único negocio y revisión de la fuente.</summary>
public sealed record ExistingAssignmentsSnapshot(
    Guid StudentId,
    IReadOnlyList<ExistingActivityCandidate> Assignments,
    string Revision);

/// <summary>Consulta una versión de ruta autoritativa sin modificarla.</summary>
public interface IRouteAssignmentVersionSource
{
    Task<RouteVersionSnapshot?> FindAsync(Guid versionId, CancellationToken cancellationToken);
}

/// <summary>Consulta las actividades concretas, incluidas referencias ahora ocultas.</summary>
public interface IRouteAssignmentCatalogSource
{
    Task<IReadOnlyList<AssignmentCatalogActivity>> FindAsync(
        IReadOnlyCollection<Guid> activityIds, CancellationToken cancellationToken);
}

/// <summary>Consulta únicamente asignaciones del negocio actual indicado.</summary>
public interface IExistingActivityAssignmentSource
{
    Task<ExistingAssignmentsSnapshot> FindActiveAsync(Guid studentId, CancellationToken cancellationToken);
}

/// <summary>Consulta aprobación verificable sin inferirla cuando la fuente no responde.</summary>
public interface IActivityApprovalSource
{
    Task<IReadOnlyList<ActivityResultStatus>> FindAsync(
        Guid studentId, IReadOnlyCollection<Guid> assignmentIds, CancellationToken cancellationToken);
}

/// <summary>Proveedor local que mantiene bloqueados los datos de aprobación hasta terminar la transacción SQL actual.</summary>
/// <remarks>Debe usar el mismo contexto y transacción del llamador, respetar el orden de bloqueos y no realizar E/S remota.</remarks>
public interface ITransactionalActivityApprovalSource : IActivityApprovalSource { }

/// <summary>Obtiene el contexto del negocio actual sin exponer operaciones de escritura CRM.</summary>
public interface IAssignmentBusinessContextSource
{
    Task<AssignmentBusinessContext?> FindCurrentAsync(Guid actorId, Guid studentId, CancellationToken cancellationToken);
}

/// <summary>Resuelve una coordinación local solo cuando existe una coincidencia única de correo.</summary>
public interface IAssignmentOwnerLookup
{
    Task<Guid?> FindUnambiguousCoordinationAsync(string email, CancellationToken cancellationToken);
}

/// <summary>Autoriza revisar una posible asignación según el contexto autoritativo.</summary>
public interface IRouteAssignmentPreviewAuthorizer
{
    Task<bool> CanReviewAsync(Guid actorId, AssignmentBusinessContext context, CancellationToken cancellationToken);
}
