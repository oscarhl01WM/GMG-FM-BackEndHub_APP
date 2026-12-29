using Hub.Models.RouteAssignments;

namespace Hub.Business.RouteAssignments;

public sealed record RoutePreviewOmission(Guid StudentId, string Code);
public sealed record StoredRoutePreview(Guid Id, Guid ActorId, Guid RouteVersionId, bool IsInvalidated,
    IReadOnlyList<RoutePreviewDraft> Businesses, IReadOnlyList<RoutePreviewOmission>? Omissions = null);

/// <summary>Revisiones calculadas por el servidor, asociadas al actor que las creó.</summary>
public interface IRoutePreviewRepository
{
    Task CreateAsync(Guid previewId, Guid actorId, IReadOnlyCollection<RoutePreviewDraft> drafts,
        DateTimeOffset createdAtUtc, CancellationToken cancellationToken);
    Task CreateWithOmissionsAsync(Guid previewId, Guid actorId, Guid routeVersionId,
        IReadOnlyCollection<RoutePreviewDraft> drafts, IReadOnlyCollection<RoutePreviewOmission> omissions,
        DateTimeOffset createdAtUtc, CancellationToken cancellationToken) =>
        omissions.Count == 0 ? CreateAsync(previewId, actorId, drafts, createdAtUtc, cancellationToken)
            : throw new NotSupportedException("El proveedor no admite omisiones durables.");
    Task<StoredRoutePreview?> FindAsync(Guid previewId, Guid actorId, CancellationToken cancellationToken);
    Task<StoredRoutePreview?> FindForUpdateAsync(Guid previewId, Guid actorId, CancellationToken cancellationToken);
    Task<bool> InvalidateAsync(Guid previewId, Guid actorId, CancellationToken cancellationToken);
}

/// <summary>Operaciones durables serializadas por actor y clave dentro de la transacción del llamador.</summary>
public interface IRouteAssignmentOperationRepository
{
    Task<RouteAssignmentOperation?> FindForUpdateAsync(Guid actorId, string key, CancellationToken cancellationToken);
    Task<RouteAssignmentOperation?> FindByIdForUpdateAsync(Guid actorId, Guid operationId, CancellationToken cancellationToken);
    Task StageAsync(RouteAssignmentOperation operation, CancellationToken cancellationToken);
}
