using Hub.Models.RouteAssignments;

namespace Hub.Business.RouteAssignments;

public sealed record RouteReplacementResult(string Code, RouteAssignment? HistoricalAssignment, RouteAssignment? NewAssignment);

/// <summary>Prepara la transición de ruta sin modificar la asignación vigente ni las actividades del negocio.</summary>
/// <remarks>La persistencia debe guardar ambas transiciones y la auditoría en una transacción protegida.</remarks>
public sealed class RouteReplacementService
{
    public RouteReplacementResult Prepare(RouteConfirmationPlan plan, RouteAssignment? current,
        bool confirmReplacement, Guid newAssignmentId, DateTimeOffset createdAtUtc)
    {
        if (plan is null || plan.ActorId == Guid.Empty || plan.StudentId == Guid.Empty ||
            plan.RouteVersionId == Guid.Empty || newAssignmentId == Guid.Empty)
            return new("invalid_input", null, null);
        if (current is not null && current.StudentId != plan.StudentId) return new("business_mismatch", null, null);
        if (current is not null && current.Status != RouteAssignmentStatus.Active) return new("route_not_active", null, null);
        if (current?.RouteVersionId != plan.PreviousRouteVersionId) return new("business_changed", null, null);
        if (current?.RouteVersionId == plan.RouteVersionId) return new("already_assigned", null, null);
        if (current is not null && !confirmReplacement) return new("replacement_not_confirmed", null, null);
        if (current?.Id == newAssignmentId) return new("invalid_input", null, null);

        RouteAssignment? historical = null;
        if (current is not null)
        {
            historical = new RouteAssignment(current.Id, current.StudentId, current.RouteVersionId,
                current.CreatedByUserId, current.CreatedAtUtc, current.Version);
            historical.MarkHistorical();
        }
        var next = new RouteAssignment(newAssignmentId, plan.StudentId, plan.RouteVersionId, plan.ActorId, createdAtUtc);
        return new("ready", historical, next);
    }
}
