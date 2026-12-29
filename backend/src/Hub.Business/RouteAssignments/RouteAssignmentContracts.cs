using System.Collections.ObjectModel;

namespace Hub.Business.RouteAssignments;

/// <summary>Datos inmutables de la versión de ruta que se va a revisar.</summary>
public sealed record RouteVersionSnapshot(
    Guid RouteId,
    Guid VersionId,
    int VersionNumber,
    string Name,
    bool IsActive,
    string Version,
    IReadOnlyList<ConcreteRouteUnit> Activities,
    IReadOnlyList<RouteRequirementUnit> Requirements)
{
    private IReadOnlyList<ConcreteRouteUnit> activities = Array.AsReadOnly(Activities.ToArray());
    private IReadOnlyList<RouteRequirementUnit> requirements = Array.AsReadOnly(Requirements.ToArray());
    public IReadOnlyList<ConcreteRouteUnit> Activities { get => activities; init => activities = Array.AsReadOnly(value.ToArray()); }
    public IReadOnlyList<RouteRequirementUnit> Requirements { get => requirements; init => requirements = Array.AsReadOnly(value.ToArray()); }
}

/// <summary>Unidad concreta de una versión; la identidad no depende del nombre visible.</summary>
public sealed record ConcreteRouteUnit(
    Guid UnitId,
    Guid ActivityId,
    Guid TypeId,
    int Position,
    bool AvailableForSelection,
    bool HasValidConfiguration,
    Guid RouteVersionId = default);

/// <summary>Espacio reservado; sus posiciones se ordenan por separado de las concretas.</summary>
public sealed record RouteRequirementUnit(Guid UnitId, Guid TypeId, int Position, Guid RouteVersionId = default);

/// <summary>Estado y revisión suministrados por la fuente autoritativa de resultados.</summary>
public sealed record ActivityApproval(bool IsApproved, string Revision);

/// <summary>Asignación existente del negocio actual, sin copiar ni modificar sus resultados.</summary>
public sealed record ExistingActivityCandidate(
    Guid AssignmentId,
    Guid StudentId,
    Guid ActivityId,
    Guid TypeId,
    DateTimeOffset AssignedAtUtc,
    bool IsActive,
    bool AvailableForSelection,
    ActivityApproval? Approval);

public sealed record RouteMatchingInput(
    Guid StudentId,
    IReadOnlyList<ConcreteRouteUnit> Activities,
    IReadOnlyList<RouteRequirementUnit> Requirements,
    IReadOnlyList<ExistingActivityCandidate> Candidates,
    IReadOnlyCollection<Guid> ExcludedActivityIds)
{
    private IReadOnlyList<ConcreteRouteUnit> activities = Array.AsReadOnly(Activities.ToArray());
    private IReadOnlyList<RouteRequirementUnit> requirements = Array.AsReadOnly(Requirements.ToArray());
    private IReadOnlyList<ExistingActivityCandidate> candidates = Array.AsReadOnly(Candidates.ToArray());
    private IReadOnlyCollection<Guid> exclusions = Array.AsReadOnly(ExcludedActivityIds.ToArray());
    public IReadOnlyList<ConcreteRouteUnit> Activities { get => activities; init => activities = Array.AsReadOnly(value.ToArray()); }
    public IReadOnlyList<RouteRequirementUnit> Requirements { get => requirements; init => requirements = Array.AsReadOnly(value.ToArray()); }
    public IReadOnlyList<ExistingActivityCandidate> Candidates { get => candidates; init => candidates = Array.AsReadOnly(value.ToArray()); }
    public IReadOnlyCollection<Guid> ExcludedActivityIds { get => exclusions; init => exclusions = Array.AsReadOnly(value.ToArray()); }
}

public enum RouteUnitKind { Activity, Requirement }
public enum RouteUnitDisposition { Create, Reuse, Pending }

/// <summary>Propuesta para una unidad; las unidades pendientes no tienen asignación vinculada.</summary>
public sealed record RouteUnitProposal(
    RouteUnitKind Kind,
    Guid UnitId,
    int Position,
    Guid? ActivityId,
    Guid? ActivityAssignmentId,
    RouteUnitDisposition Disposition);

public sealed record RouteMatchResult(
    IReadOnlyList<RouteUnitProposal> Units,
    IReadOnlyDictionary<Guid, string> ApprovalRevisions)
{
    private IReadOnlyList<RouteUnitProposal> units = Array.AsReadOnly(Units.ToArray());
    private IReadOnlyDictionary<Guid, string> approvalRevisions =
        new ReadOnlyDictionary<Guid, string>(new Dictionary<Guid, string>(ApprovalRevisions));
    public IReadOnlyList<RouteUnitProposal> Units { get => units; init => units = Array.AsReadOnly(value.ToArray()); }
    public IReadOnlyDictionary<Guid, string> ApprovalRevisions
    { get => approvalRevisions; init => approvalRevisions = new ReadOnlyDictionary<Guid, string>(new Dictionary<Guid, string>(value)); }
}

/// <summary>Informa un conflicto de la revisión sin convertir una dependencia ausente en aprobación.</summary>
public sealed class RouteMatchingException(string code) : Exception(code)
{
    public string Code { get; } = code;
}
