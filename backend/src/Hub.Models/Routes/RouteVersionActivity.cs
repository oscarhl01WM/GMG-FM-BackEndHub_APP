namespace Hub.Models.Routes;

/// <summary>Una aparición concreta e identificable de una actividad.</summary>
public sealed class RouteVersionActivity
{
    private RouteVersionActivity() { }

    public RouteVersionActivity(Guid id, Guid routeVersionId, Guid activityId, int position)
    {
        if (id == Guid.Empty || routeVersionId == Guid.Empty || activityId == Guid.Empty || position < 1)
            throw new ArgumentException("La aparición debe tener identificadores y posición válidos.");
        Id = id;
        RouteVersionId = routeVersionId;
        ActivityId = activityId;
        Position = position;
    }

    public Guid Id { get; private set; }
    public Guid RouteVersionId { get; private set; }
    public Guid ActivityId { get; private set; }
    public int Position { get; private set; }
}
