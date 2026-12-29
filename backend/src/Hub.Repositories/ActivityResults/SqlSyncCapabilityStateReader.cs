using Hub.Business.ActivityResults;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hub.Repositories.ActivityResults;

/// <summary>Bloquea la capacidad compartida hasta el final de la transacción en curso.</summary>
public sealed class SqlSyncCapabilityStateReader(HubDbContext db) : ISyncCapabilityStateReader
{
    public async Task<SyncCapabilityState> ReadLockedAsync(CancellationToken cancellationToken)
    {
        if (!db.Database.IsSqlServer() || db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("La evidencia requiere una transacción SQL Server.");
        const int singleton = 1;
        var row = await db.SyncCapabilityStates.FromSqlInterpolated(
            $"SELECT * FROM [ACTIVITY_SYNC_CAPABILITY] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {singleton}")
            .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        return row is null || !Enum.IsDefined(typeof(SyncCapabilityState), row.State)
            ? SyncCapabilityState.Unknown : (SyncCapabilityState)row.State;
    }
}