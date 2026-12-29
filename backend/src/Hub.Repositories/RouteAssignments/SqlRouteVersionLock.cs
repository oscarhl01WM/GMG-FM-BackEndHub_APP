using Hub.Business.RouteAssignments;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hub.Repositories.RouteAssignments;

/// <summary>Protege la fila real de versión usando la transacción SQL Server existente.</summary>
/// <remarks>El llamador adquiere primero los tipos de actividad según el protocolo compartido con edición y copia.</remarks>
public sealed class SqlRouteVersionLock(HubDbContext db) : IRouteVersionLock
{
    public async Task<LockedRouteVersion?> AcquireAsync(Guid versionId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (versionId == Guid.Empty) throw new RouteVersionLockException("invalid_input");
        if (!db.Database.IsSqlServer()) throw new RouteVersionLockException("provider_unsupported");
        if (db.Database.CurrentTransaction is null) throw new RouteVersionLockException("transaction_required");

        var version = await db.RouteVersions.FromSqlInterpolated(
            $"SELECT * FROM [ROUTE_VERSION] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {versionId}")
            .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (version is null) return null;
        if (version.Version is not { Length: > 0 }) throw new RouteVersionLockException("version_unavailable");
        return new(version.Id, version.RouteId, version.VersionNumber, version.IsActive, Convert.ToBase64String(version.Version));
    }
}
