using System.Collections.ObjectModel;

namespace Hub.Business.RouteAssignments;

/// <summary>Instrucciones candidatas para una futura transacción de un negocio.</summary>
public sealed record RouteConfirmationPlan(Guid ActorId, Guid StudentId, Guid RouteVersionId,
    Guid? PreviousRouteVersionId, string RouteRevision, string BusinessRevision, string AssignmentsRevision,
    IReadOnlyDictionary<Guid, string> CatalogRevisions, IReadOnlyDictionary<Guid, string> ApprovalRevisions,
    IReadOnlyList<RouteUnitProposal> Units, IReadOnlyList<Guid> ExcludedActivityIds);
public sealed record RouteConfirmationPlanResult(string Code, RouteConfirmationPlan? Plan);

/// <summary>Prepara una propuesta sin realizar mutaciones ni generar asignaciones.</summary>
public sealed class RouteConfirmationPlanBuilder(RouteConfirmationValidator validator)
{
    public RouteConfirmationPlanResult Build(RouteConfirmationValidationInput input)
    {
        var decision = validator.Validate(input);
        if (decision.Code != "ready") return new(decision.Code, null);

        var draft = input.Current;
        var units = draft.Match.Units;
        var excluded = draft.ExcludedActivityIds.ToHashSet();
        if (units.GroupBy(x => (x.Kind, x.Position)).Any(x => x.Count() != 1) ||
            units.Where(x => x.Disposition != RouteUnitDisposition.Pending).GroupBy(x => x.ActivityId).Any(x => x.Count() != 1) ||
            units.Where(x => x.Disposition == RouteUnitDisposition.Reuse).GroupBy(x => x.ActivityAssignmentId).Any(x => x.Count() != 1) ||
            units.Any(x => !ValidUnit(x, excluded)))
            return new("review_unavailable", null);

        var concreteIds = units.Where(x => x.Kind == RouteUnitKind.Activity).Select(x => x.ActivityId!.Value).ToHashSet();
        if (!concreteIds.SetEquals(draft.CatalogRevisions.Keys)) return new("review_unavailable", null);
        return new("ready", new(draft.ActorId, draft.StudentId, draft.RouteVersionId, input.CurrentRouteVersionId,
            draft.RouteRevision, draft.BusinessRevision, draft.AssignmentsRevision,
            new ReadOnlyDictionary<Guid, string>(new Dictionary<Guid, string>(draft.CatalogRevisions)),
            new ReadOnlyDictionary<Guid, string>(new Dictionary<Guid, string>(draft.Match.ApprovalRevisions)),
            Array.AsReadOnly(units.ToArray()), Array.AsReadOnly(draft.ExcludedActivityIds.Distinct().ToArray())));
    }

    private static bool ValidUnit(RouteUnitProposal unit, HashSet<Guid> excluded)
    {
        if (unit.ActivityId == Guid.Empty || unit.ActivityAssignmentId == Guid.Empty) return false;
        if (unit.Kind == RouteUnitKind.Activity && unit.ActivityId is null) return false;
        return unit.Disposition switch
        {
            RouteUnitDisposition.Create => unit.Kind == RouteUnitKind.Activity && unit.ActivityId is Guid activityId &&
                unit.ActivityAssignmentId is null && !excluded.Contains(activityId),
            RouteUnitDisposition.Reuse => unit.ActivityId is Guid activityId && unit.ActivityAssignmentId is not null &&
                !excluded.Contains(activityId),
            RouteUnitDisposition.Pending => unit.ActivityAssignmentId is null &&
                (unit.Kind == RouteUnitKind.Requirement ? unit.ActivityId is null : excluded.Contains(unit.ActivityId!.Value)),
            _ => false,
        };
    }
}
