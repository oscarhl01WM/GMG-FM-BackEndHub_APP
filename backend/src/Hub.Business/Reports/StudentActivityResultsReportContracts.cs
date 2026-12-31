using System.Text.Json.Serialization;
using Hub.Business.ActivityTracking;

namespace Hub.Business.Reports;

/// <summary>Filtros de la consulta individual; no son autorizaciones.</summary>
public sealed class StudentActivityResultsRequest
{
    public string BusinessState { get; init; } = "Activo";
    public string? Period { get; init; }
    public string? Coordination { get; init; }
    public string? Route { get; init; }
    public string? Activity { get; init; }
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 25;
}

public sealed record IndividualValue(string State,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Value = null);
public sealed record IndividualRoute(string Name, int Version);
public sealed record IndividualRouteValue(string State,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IndividualRoute? Value = null);
public sealed record IndividualActivity(string Name, string Type);
public sealed record IndividualModule(string Name, IndividualValue Result);
public sealed record IndividualField(string Name, bool Required, IndividualValue Value);
public sealed record IndividualCollection<T>(string State, IReadOnlyList<T> Items);
public sealed record IndividualResult(IndividualValue Criterion, IndividualValue Capture,
    IndividualValue ActivityCompletion, IndividualValue Result, IndividualCollection<IndividualModule> Modules,
    IndividualCollection<IndividualField> Fields);
public sealed record StudentActivityResultsItem(Guid RowId, IndividualValue Student, IndividualValue Identification,
    string BusinessState, IndividualValue Period, IndividualValue Coordination, IndividualActivity Activity,
    IndividualRouteValue Route, IndividualValue Criterion, IndividualValue Capture,
    IndividualValue ActivityCompletion, IndividualValue Result, IndividualCollection<IndividualModule> Modules,
    IndividualCollection<IndividualField> Fields, IndividualValue? FirstName = null, IndividualValue? LastName = null,
    IndividualValue? Email = null, IndividualValue? Phone = null, IndividualValue? LocalStudentId = null,
    IndividualValue? HubspotDealId = null, IndividualValue? HubspotContactId = null, IndividualValue? AssociationGeneration = null,
    IndividualValue? Pipeline = null, IndividualValue? TechnicalSpecialty = null, IndividualValue? HubspotSpecialty = null,
    IndividualValue? CoordinatorId = null, IndividualValue? Archived = null);
public sealed record IndividualOption(string Value, string Label);
public sealed record IndividualFilters(IReadOnlyList<IndividualOption> Periods,
    IReadOnlyList<IndividualOption> Routes, IReadOnlyList<IndividualOption> Coordinations);
public sealed record IndividualDataStatus(bool Partial, bool Outdated, DateTimeOffset? OldestAffectedAtUtc);
public sealed record StudentActivityResultsPage(IReadOnlyList<StudentActivityResultsItem> Items, int Page, int PageSize,
    int TotalItems, int TotalPages, bool PageAdjusted, IndividualFilters Filters, string SelectedCoordination,
    IndividualDataStatus DataStatus);

/// <summary>Recibe solo negocios cuya lectura ya fue autorizada.</summary>
public interface IIndividualAssignmentQuery
{
    Task<IReadOnlyList<TrackingAssignment>> ReadAsync(IReadOnlyList<Guid> authorizedBusinessIds, CancellationToken cancellationToken);
}

/// <summary>Obtiene resultados exclusivamente para asignaciones autorizadas.</summary>
public interface IIndividualResultsSource
{
    Task<IReadOnlyDictionary<Guid, IndividualResult>> ReadAsync(IReadOnlyList<Guid> authorizedAssignmentIds,
        CancellationToken cancellationToken);
}
