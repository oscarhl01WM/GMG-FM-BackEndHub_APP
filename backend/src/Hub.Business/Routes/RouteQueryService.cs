namespace Hub.Business.Routes;

/// <summary>Consulta las versiones guardadas y su composición.</summary>
public sealed class RouteQueryService(IRouteStore store)
{
    public Task<IReadOnlyList<RouteVersionView>> ListAsync(bool includeInactive, CancellationToken cancellationToken) =>
        store.ListAsync(includeInactive, cancellationToken);
    public Task<RouteVersionView?> FindAsync(Guid versionId, CancellationToken cancellationToken) =>
        store.FindAsync(versionId, cancellationToken);
}
