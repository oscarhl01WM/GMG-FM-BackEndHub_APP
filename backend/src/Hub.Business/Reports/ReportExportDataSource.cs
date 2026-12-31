using System.Text.Json;

namespace Hub.Business.Reports;

/// <summary>Reutiliza las consultas autorizadas para obtener todas sus filas antes de paginar.</summary>
public sealed class ReportExportDataSource(StudentRouteProgressReportService route,
    ActivityTrackingReportService tracking, StudentActivityResultsReportService results) : IReportExportDataSource
{
    public async Task<ReportExportData> ReadAsync(Guid actorId, ReportExportSelection selection,
        IReadOnlyDictionary<string, JsonElement> filters, IReadOnlyList<Guid> authorizedBusinesses, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(filters);
        ArgumentNullException.ThrowIfNull(authorizedBusinesses);
        var allowed = authorizedBusinesses.ToHashSet();
        if (allowed.Contains(Guid.Empty)) throw new UnauthorizedAccessException();
        var columnIds = selection.Columns.Select(column => column.Id).ToArray();
        switch (selection.Report)
        {
            case "student-route-progress":
            {
                var page = await route.ListForExportAsync(actorId, new StudentRouteProgressRequest
                {
                    BusinessState = Text(filters, "businessState") ?? "Activo",
                    Period = Text(filters, "period"), Coordination = Text(filters, "coordination"),
                    Route = Text(filters, "route"), TrackingStatus = Text(filters, "trackingStatus")
                }, allowed, cancellationToken);
                if (page.Items.Any(row => !allowed.Contains(row.RowId))) throw new UnauthorizedAccessException();
                var rows = page.Items.Select(row => ReportExportProjection.StudentRouteProgress(row, columnIds)).ToArray();
                return new(rows, allowed.ToArray(), page.DataStatus.ResultsPartial);
            }
            case "activity-tracking":
            {
                var page = await tracking.ListForExportAsync(actorId, new ActivityTrackingReportParameters(
                    Period: Text(filters, "period"), RouteId: Identifier(filters, "routeId"),
                    WithoutRoute: Boolean(filters, "withoutRoute"), ActivityTypeId: Identifier(filters, "activityTypeId"),
                    CoordinatorId: Text(filters, "coordinatorId")), allowed, cancellationToken);
                var rows = page.Items.Select(row => ReportExportProjection.ActivityTracking(row, columnIds)).ToArray();
                return new(rows, allowed.ToArray(), page.DataStatus.Partial);
            }
            case "student-activity-results":
            {
                var page = await results.ListForExportAsync(actorId, new StudentActivityResultsRequest
                {
                    BusinessState = Text(filters, "businessState") ?? "Activo",
                    Period = Text(filters, "period"), Coordination = Text(filters, "coordination"),
                    Route = Text(filters, "route"), Activity = Text(filters, "activity")
                }, allowed, cancellationToken);
                var rows = page.Items.Select(row => ReportExportProjection.StudentActivityResults(row, columnIds)).ToArray();
                return new(rows, allowed.ToArray(), page.DataStatus.Partial);
            }
            default: throw new ArgumentException("Reporte inválido.", nameof(selection));
        }
    }

    private static string? Text(IReadOnlyDictionary<string, JsonElement> filters, string name)
    {
        if (!filters.TryGetValue(name, out var value) || value.ValueKind == JsonValueKind.Null) return null;
        if (value.ValueKind != JsonValueKind.String) throw new ArgumentException("Filtro inválido.");
        var text = value.GetString();
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private static Guid? Identifier(IReadOnlyDictionary<string, JsonElement> filters, string name)
    {
        var text = Text(filters, name);
        if (text is null) return null;
        if (!Guid.TryParse(text, out var id) || id == Guid.Empty) throw new ArgumentException("Filtro inválido.");
        return id;
    }

    private static bool Boolean(IReadOnlyDictionary<string, JsonElement> filters, string name)
    {
        if (!filters.TryGetValue(name, out var value) || value.ValueKind == JsonValueKind.Null) return false;
        return value.ValueKind switch
        {
            JsonValueKind.True => true, JsonValueKind.False => false,
            _ => throw new ArgumentException("Filtro inválido.")
        };
    }
}
