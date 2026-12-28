namespace Hub.Business.Routes;

/// <summary>Acceso a datos de rutas sin consultar el historial de asignaciones.</summary>
public interface IRouteStore
{
    Task<IReadOnlyList<RouteTypeOption>> GetTypesAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<RouteActivityOption>> GetActivitiesAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<RouteVersionView>> ListAsync(bool includeInactive, CancellationToken cancellationToken);
    Task<RouteVersionView?> FindAsync(Guid versionId, CancellationToken cancellationToken);
    Task<RouteCopyPreview?> PreviewAsync(Guid versionId, CancellationToken cancellationToken);
    Task<RouteWriteResult> CreateAsync(Guid actorId, RouteWriteInput input, CancellationToken cancellationToken);
    Task<RouteWriteResult> CopyAsync(Guid actorId, Guid versionId, RouteCopyInput input, CancellationToken cancellationToken);
    Task<RouteWriteResult> SetStatusAsync(Guid versionId, RouteStatusInput input, CancellationToken cancellationToken);
}
