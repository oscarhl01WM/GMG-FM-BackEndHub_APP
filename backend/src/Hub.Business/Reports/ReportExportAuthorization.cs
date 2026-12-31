namespace Hub.Business.Reports;

/// <summary>Comprueba la sesión autenticada sin requerir una transacción prolongada.</summary>
public interface IReportSessionValidator
{
    Task<bool> IsValidAsync(Guid actorId, CancellationToken cancellationToken);
}

/// <summary>Resuelve los permisos de columnas vigentes para la cuenta y el reporte.</summary>
public interface IReportExportColumnAuthorization
{
    Task<IReadOnlySet<string>> GetAllowedAsync(Guid actorId, string report, CancellationToken cancellationToken);
}

/// <summary>Usa los permisos existentes de lectura para las columnas del reporte seleccionado.</summary>
public sealed class ReportExportColumnAuthorization(ReportAuthorization authorization, IReportSessionValidator sessions)
    : IReportExportColumnAuthorization
{
    public async Task<IReadOnlySet<string>> GetAllowedAsync(Guid actorId, string report, CancellationToken cancellationToken)
    {
        if (actorId == Guid.Empty || !await sessions.IsValidAsync(actorId, cancellationToken))
            throw new UnauthorizedAccessException();
        await authorization.AuthorizeAsync(actorId, [], cancellationToken);
        return new ReportColumnCatalog().Get(report).Select(column => column.Id).ToHashSet(StringComparer.Ordinal);
    }
}

/// <summary>Revalida acceso fuera de la captura, después de generar el libro y antes de responder.</summary>
public sealed class ReportExportAuthorization(
    ReportAuthorization authorization, IReportSessionValidator sessions, IReportExportColumnAuthorization columns)
{
    public async Task RevalidateAsync(Guid actorId, string report, IReadOnlyCollection<Guid> businessIds,
        IReadOnlyCollection<string> columnIds, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(report);
        ArgumentNullException.ThrowIfNull(businessIds);
        ArgumentNullException.ThrowIfNull(columnIds);
        cancellationToken.ThrowIfCancellationRequested();
        if (actorId == Guid.Empty || columnIds.Count == 0 || columnIds.Any(string.IsNullOrWhiteSpace) ||
            !await sessions.IsValidAsync(actorId, cancellationToken))
            throw new UnauthorizedAccessException();

        var requested = businessIds.ToHashSet();
        if (requested.Contains(Guid.Empty)) throw new UnauthorizedAccessException();
        var authorized = await authorization.AuthorizeAsync(actorId, requested.ToArray(), cancellationToken);
        if (!requested.SetEquals(authorized)) throw new UnauthorizedAccessException();

        // La fuente se consulta de nuevo: una selección anterior no constituye autorización.
        var allowedColumns = await columns.GetAllowedAsync(actorId, report, cancellationToken);
        if (allowedColumns is null || columnIds.Any(id => !allowedColumns.Contains(id)) ||
            !await sessions.IsValidAsync(actorId, cancellationToken))
            throw new UnauthorizedAccessException();
    }
}
