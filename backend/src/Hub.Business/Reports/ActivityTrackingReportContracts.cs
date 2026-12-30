namespace Hub.Business.Reports;

public sealed record ActivityTrackingReportParameters(string? Period = null, Guid? RouteId = null,
    bool WithoutRoute = false, Guid? ActivityTypeId = null, string? CoordinatorId = null,
    int Page = 1, int PageSize = 25);

public sealed record ReportRow(Guid? RouteId, string RouteName, Guid ActivityId, string ActivityName,
    Guid ActivityTypeId, string ActivityTypeName, int Assigned, int InProgress, int Completed);

public sealed record ReportValueOption(string Value, string Label);
public sealed record ReportIdOption(Guid Id, string Name);
public sealed record ReportCoordinatorOption(string Id, string Name);
public sealed record ReportFilters(IReadOnlyList<ReportValueOption> Periods,
    IReadOnlyList<ReportIdOption> Routes, IReadOnlyList<ReportIdOption> ActivityTypes,
    IReadOnlyList<ReportCoordinatorOption> Coordinators);
public sealed record ReportDataStatus(bool Partial, bool HubspotOutdated, DateTimeOffset? OldestFetchedAtUtc);
public sealed record ReportPage(IReadOnlyList<ReportRow> Items, int Page, int PageSize,
    int TotalRows, int TotalPages, ReportFilters Filters, ReportDataStatus DataStatus);

/// <summary>Proyecciones internas: no forman parte de la respuesta HTTP.</summary>
public sealed record ReportRouteVersion(Guid VersionId, Guid RouteId, int Number, string Name, bool Active);
public sealed record ReportRouteActivity(Guid VersionId, Guid ActivityId, string ActivityName,
    Guid ActivityTypeId, string ActivityTypeName);
public sealed record ReportAssignmentSnapshot(Guid AssignmentId, Guid BusinessId, Guid ActivityId,
    string ActivityName, Guid ActivityTypeId, string ActivityTypeName, Guid? RouteVersionId,
    string CriterionSnapshot, string TemplateSnapshot, string? ResultValues);
public sealed record ActivityTrackingReportSnapshot(IReadOnlyList<ReportRouteVersion> Versions,
    IReadOnlyList<ReportRouteActivity> RouteActivities, IReadOnlyList<ReportAssignmentSnapshot> Assignments);

/// <summary>Lee una instantánea coherente del catálogo y negocios autorizados y activos.</summary>
public interface IActivityTrackingReportQuery
{
    Task<ActivityTrackingReportSnapshot> ReadAsync(IReadOnlyList<Guid> authorizedActiveBusinessIds,
        CancellationToken cancellationToken);
}
