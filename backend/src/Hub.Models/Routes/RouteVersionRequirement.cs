namespace Hub.Models.Routes;

/// <summary>Una unidad de requisito por tipo sin asignación implícita.</summary>
public sealed class RouteVersionRequirement
{
    private RouteVersionRequirement() { }

    public RouteVersionRequirement(Guid id, Guid routeVersionId, Guid activityTypeId, int position)
    {
        if (id == Guid.Empty || routeVersionId == Guid.Empty || activityTypeId == Guid.Empty || position < 1)
            throw new ArgumentException("El requisito debe tener identificadores y posición válidos.");
        Id = id;
        RouteVersionId = routeVersionId;
        ActivityTypeId = activityTypeId;
        Position = position;
    }

    public Guid Id { get; private set; }
    public Guid RouteVersionId { get; private set; }
    public Guid ActivityTypeId { get; private set; }
    public int Position { get; private set; }
}
