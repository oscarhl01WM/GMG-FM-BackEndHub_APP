namespace Hub.Business.RouteAssignments;

/// <summary>Datos de la versión leídos mientras se conserva la protección transaccional.</summary>
public sealed record LockedRouteVersion(Guid VersionId, Guid RouteId, int VersionNumber, bool IsActive, string Revision);

public sealed class RouteVersionLockException(string code) : Exception(code)
{
    public string Code { get; } = code;
}

/// <summary>Protege una versión hasta el commit o rollback de la transacción del llamador.</summary>
public interface IRouteVersionLock
{
    Task<LockedRouteVersion?> AcquireAsync(Guid versionId, CancellationToken cancellationToken);
}
