using System.Data;
using Hub.Business.Reports;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hub.Repositories.Reports;

/// <summary>Agrupa las lecturas de un reporte sin mantener la transacción durante la descarga.</summary>
public sealed class ReportReadSnapshot(HubDbContext db) : IReportReadSnapshot
{
    public async Task<T> CaptureAsync<T>(Func<CancellationToken, Task<T>> read, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(read);
        cancellationToken.ThrowIfCancellationRequested();
        if (!db.Database.IsSqlServer())
            throw new InvalidOperationException("La captura requiere SQL Server y una transacción real.");
        if (db.Database.CurrentTransaction is not null)
            throw new InvalidOperationException("La captura no admite transacciones anidadas.");
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var result = await read(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        await transaction.CommitAsync(cancellationToken);
        return result;
    }
}
