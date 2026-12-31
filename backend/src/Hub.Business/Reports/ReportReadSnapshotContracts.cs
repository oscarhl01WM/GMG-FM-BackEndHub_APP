namespace Hub.Business.Reports;

/// <summary>Captura lecturas relacionadas dentro de una unidad de trabajo coherente.</summary>
public interface IReportReadSnapshot
{
    Task<T> CaptureAsync<T>(Func<CancellationToken, Task<T>> read, CancellationToken cancellationToken);
}

/// <summary>Adquiere bloqueos antes de leer negocios y su caché.</summary>
public interface IReportSnapshotLockProvider
{
    Task<IReadOnlyList<Guid>> AcquireAsync(Guid actorId, CancellationToken cancellationToken);
}
