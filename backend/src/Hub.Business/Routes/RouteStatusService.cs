namespace Hub.Business.Routes;

/// <summary>Gestiona la disponibilidad de una versión sin modificar su contenido.</summary>
public sealed class RouteStatusService(IRouteStore store)
{
    public Task<RouteWriteResult> SetStatusAsync(Guid versionId, RouteStatusInput? input, CancellationToken cancellationToken)
    {
        if (versionId == Guid.Empty || input is null || !RouteToken.IsValid(input.Version))
            return Task.FromResult(new RouteWriteResult("invalid_input"));
        return store.SetStatusAsync(versionId, input, cancellationToken);
    }
}
