namespace Hub.Business.Routes;

/// <summary>Permite copiar una versión sin depender del historial de asignaciones.</summary>
public sealed class CopyRouteVersionService(IRouteStore store)
{
    public Task<RouteCopyPreview?> PreviewAsync(Guid versionId, CancellationToken cancellationToken) =>
        store.PreviewAsync(versionId, cancellationToken);

    public Task<RouteWriteResult> CopyAsync(Guid actorId, Guid versionId, RouteCopyInput? input, CancellationToken cancellationToken)
    {
        if (actorId == Guid.Empty || versionId == Guid.Empty || input is null || !RouteToken.IsValid(input.SourceVersion) ||
            !RouteInputRules.IsValid(input.Name, input.Activities, input.Requirements, true))
            return Task.FromResult(new RouteWriteResult("invalid_input"));
        return store.CopyAsync(actorId, versionId, input, cancellationToken);
    }
}

/// <summary>Valida la representación opaca de la versión de SQL Server.</summary>
public static class RouteToken
{
    public static bool IsValid(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        try { return Convert.FromBase64String(value).Length == 8; }
        catch (FormatException) { return false; }
    }
}
