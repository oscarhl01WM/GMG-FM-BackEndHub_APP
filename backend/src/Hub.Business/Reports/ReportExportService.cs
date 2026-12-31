using System.Text.Json;
using Hub.Business.Students;

namespace Hub.Business.Reports;

/// <summary>Filas y negocios realmente utilizados por el reporte autorizado.</summary>
public sealed record ReportExportData(IReadOnlyList<IReadOnlyList<ReportCell>> Rows,
    IReadOnlyList<Guid> UsedBusinessIds, bool Partial);

/// <summary>Lee la proyección completa dentro de la captura; no convierte excepciones en parcialidad.</summary>
public interface IReportExportDataSource
{
    Task<ReportExportData> ReadAsync(Guid actorId, ReportExportSelection selection,
        IReadOnlyDictionary<string, JsonElement> filters, IReadOnlyList<Guid> authorizedBusinesses,
        CancellationToken cancellationToken);
}

/// <summary>Genera el libro sin escribir archivos persistentes.</summary>
public interface IReportWorkbookWriter
{
    byte[] Write(IReadOnlyList<ReportColumn> columns, IReadOnlyList<IReadOnlyList<ReportCell>> rows,
        string missingText = "Sin dato");
}

public sealed class ReportExportPartialException : Exception;
public sealed class ReportExportEmptyException : Exception;

public interface IReportExportService
{
    Task<byte[]> ExportAsync(Guid actorId, string report, IReadOnlyDictionary<string, JsonElement> filters,
        IReadOnlyList<string> columnIds, bool acceptPartial, CancellationToken cancellationToken);
}

/// <summary>Prepara el resultado completo y revalida permisos antes de entregar el libro.</summary>
public sealed class ReportExportService(
    IStudentDirectoryRepository students,
    ReportAuthorization authorization,
    IReportExportDataSource source,
    IReportWorkbookWriter writer,
    IReportExportColumnAuthorization columns,
    ReportExportAuthorization revalidation) : IReportExportService
{
    public async Task<byte[]> ExportAsync(Guid actorId, string report,
        IReadOnlyDictionary<string, JsonElement> filters, IReadOnlyList<string> columnIds,
        bool acceptPartial, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filters);
        ArgumentNullException.ThrowIfNull(columnIds);
        cancellationToken.ThrowIfCancellationRequested();
        var frozenFilters = FreezeFilters(report, filters);
        var allowedColumns = await columns.GetAllowedAsync(actorId, report, cancellationToken);
        if (allowedColumns is null) throw new UnauthorizedAccessException();
        var selection = ReportExportSelection.Create(report, columnIds.ToArray(), acceptPartial, allowedColumns);

        // Las consultas ya autorizan la cuenta y cada negocio, y registran sus denegaciones.
        await authorization.AuthorizeAsync(actorId, [], cancellationToken);
        var references = await students.ListAsync(cancellationToken);
        var authorizedBusinesses = await authorization.AuthorizeAsync(actorId, references.Select(item => item.Id).ToArray(), cancellationToken);
        var data = await source.ReadAsync(actorId, selection, frozenFilters, authorizedBusinesses, cancellationToken);
        if (data is null || data.Rows is null || data.UsedBusinessIds is null)
            throw new InvalidOperationException("La fuente del reporte no devolvió un resultado válido.");
        var authorized = authorizedBusinesses.ToHashSet();
        if (data.UsedBusinessIds.Any(id => id == Guid.Empty || !authorized.Contains(id)))
            throw new UnauthorizedAccessException();

        if (data.Partial && !selection.AcceptPartial) throw new ReportExportPartialException();
        if (!data.Partial && data.Rows.Count == 0) throw new ReportExportEmptyException();
        cancellationToken.ThrowIfCancellationRequested();
        var missingText = report == "student-activity-results" ? "-" : "Sin dato";
        var bytes = writer.Write(selection.Columns, data.Rows, missingText);
        try
        {
            await revalidation.RevalidateAsync(actorId, report, data.UsedBusinessIds,
                selection.Columns.Select(column => column.Id).ToArray(), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return bytes;
        }
        catch
        {
            Array.Clear(bytes);
            throw;
        }
    }

    private static IReadOnlyDictionary<string, JsonElement> FreezeFilters(string report,
        IReadOnlyDictionary<string, JsonElement> filters)
    {
        string[] names = report switch
        {
            "student-route-progress" => ["businessState", "period", "coordination", "route", "trackingStatus"],
            "activity-tracking" => ["period", "routeId", "withoutRoute", "activityTypeId", "coordinatorId"],
            "student-activity-results" => ["businessState", "period", "coordination", "route", "activity"],
            _ => throw new ArgumentException("Reporte inválido.", nameof(report))
        };
        var allowed = names.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in filters)
        {
            if (!allowed.Contains(key) || result.ContainsKey(key))
                throw new ArgumentException("Filtros inválidos.", nameof(filters));
            var isBoolean = string.Equals(key, "withoutRoute", StringComparison.OrdinalIgnoreCase);
            if (value.ValueKind != JsonValueKind.Null &&
                (isBoolean ? value.ValueKind is not (JsonValueKind.True or JsonValueKind.False) :
                    value.ValueKind != JsonValueKind.String))
                throw new ArgumentException("Filtros inválidos.", nameof(filters));
            result.Add(key, value.Clone());
        }
        if (result.TryGetValue("withoutRoute", out var withoutRoute) && withoutRoute.ValueKind == JsonValueKind.True &&
            result.TryGetValue("routeId", out var routeId) && routeId.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(routeId.GetString()))
            throw new ArgumentException("Filtros inválidos.", nameof(filters));
        return result;
    }
}
