using Hub.Business.RouteAssignments;

namespace Hub.Business.Reports;

public sealed class StudentRouteProgressRequest
{
    public string BusinessState { get; init; } = "Activo";
    public string? Period { get; init; }
    public string? Coordination { get; init; }
    public string? Route { get; init; }
    public string? TrackingStatus { get; init; }
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 25;
}
public sealed record StudentRouteProgressItem(Guid RowId, IndividualValue Student, IndividualValue Identification,
    IndividualValue Specialty, IndividualValue Coordination, IndividualValue Period, string BusinessState,
    CurrentRouteValue CurrentRoute, RouteProgressValue RouteProgress, string TrackingStatus,
    IndividualValue? FirstName = null, IndividualValue? LastName = null, IndividualValue? Email = null, IndividualValue? Phone = null,
    IndividualValue? LocalStudentId = null, IndividualValue? HubspotDealId = null, IndividualValue? HubspotContactId = null,
    IndividualValue? AssociationGeneration = null, IndividualValue? Pipeline = null, IndividualValue? TechnicalSpecialty = null,
    IndividualValue? HubspotSpecialty = null, IndividualValue? Archived = null);
public sealed record RouteReportDataStatus(bool Partial, bool Outdated, DateTimeOffset? OldestAffectedAtUtc,
    bool RouteFilterPartial, bool TrackingFilterPartial, bool PeriodFilterPartial, bool CoordinationFilterPartial,
    bool RouteOptionsPartial, bool PeriodOptionsPartial, bool CoordinationOptionsPartial, bool ResultsPartial);
public sealed record StudentRouteProgressPage(IReadOnlyList<StudentRouteProgressItem> Items, int Page, int PageSize,
    int TotalItems, int TotalPages, bool PageAdjusted, IndividualFilters Filters, string SelectedCoordination,
    RouteReportDataStatus DataStatus);
