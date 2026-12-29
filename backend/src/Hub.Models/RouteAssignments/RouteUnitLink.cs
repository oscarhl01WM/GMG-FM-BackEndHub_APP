namespace Hub.Models.RouteAssignments;

public enum RouteLinkKind { Activity, Requirement }

/// <summary>Relación candidata entre una unidad de ruta y una asignación de actividad.</summary>
public sealed class RouteUnitLink
{
    public RouteUnitLink(Guid routeAssignmentId, Guid unitId, RouteLinkKind unitKind, Guid activityAssignmentId)
    {
        if (routeAssignmentId == Guid.Empty || unitId == Guid.Empty || activityAssignmentId == Guid.Empty || !Enum.IsDefined(unitKind))
            throw new ArgumentException("La relación requiere identificadores y clase de unidad válidos.");
        RouteAssignmentId = routeAssignmentId;
        UnitId = unitId;
        UnitKind = unitKind;
        ActivityAssignmentId = activityAssignmentId;
    }

    public Guid RouteAssignmentId { get; }
    public Guid UnitId { get; }
    public RouteLinkKind UnitKind { get; }
    public Guid ActivityAssignmentId { get; }
}
