namespace Hub.Models.RouteAssignments;

/// <summary>Exclusión de una actividad para todas las unidades de una asignación de ruta.</summary>
public sealed class RouteActivityExclusion
{
    public RouteActivityExclusion(Guid routeAssignmentId, Guid activityId, Guid actorId, DateTimeOffset createdAtUtc)
    {
        if (routeAssignmentId == Guid.Empty || activityId == Guid.Empty || actorId == Guid.Empty)
            throw new ArgumentException("La exclusión requiere ruta, actividad y actor.");
        RouteAssignmentId = routeAssignmentId;
        ActivityId = activityId;
        ActorId = actorId;
        CreatedAtUtc = createdAtUtc.ToUniversalTime();
    }

    public Guid RouteAssignmentId { get; }
    public Guid ActivityId { get; }
    public Guid ActorId { get; }
    public DateTimeOffset CreatedAtUtc { get; }
}
