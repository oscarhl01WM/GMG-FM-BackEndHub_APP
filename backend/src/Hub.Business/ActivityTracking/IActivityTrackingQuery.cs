namespace Hub.Business.ActivityTracking;

/// <summary>Datos de asignaciones autorizadas, sin leer perfiles ni ejecutar consultas remotas.</summary>
public sealed record TrackingAssignment(Guid AssignmentId, Guid StudentId, bool Retired,
    string ActivityType, string Activity, string CriterionSnapshot, string TemplateSnapshot,
    Guid? RouteVersionId, string? RouteName, int? RouteVersion, bool RouteUnavailable = false);

public interface IActivityTrackingQuery
{
    Task<IReadOnlyList<TrackingAssignment>> ReadAsync(IReadOnlyList<Guid> authorizedStudentIds,
        CancellationToken cancellationToken);
}
