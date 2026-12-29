using Hub.Models.RouteAssignments;

namespace Hub.Business.RouteAssignments;

public sealed record RouteLinkingState(RouteAssignment Assignment, RouteVersionSnapshot Version,
    IReadOnlyList<RouteUnitLink> Links, IReadOnlyList<RouteActivityExclusion> Exclusions);

public sealed class RouteLinkingException(string code) : Exception(code)
{
    public string Code { get; } = code;
}

/// <summary>Calcula cambios manuales sin persistir ni modificar asignaciones o resultados.</summary>
/// <remarks>El llamador debe autorizar y releer fuentes dentro del protocolo transaccional antes de guardar.</remarks>
public sealed class RouteLinkingService
{
    public RouteLinkingState LinkManually(RouteLinkingState state, Guid unitId, ExistingActivityCandidate candidate)
    {
        Validate(state, candidate);
        var (kind, activityId, typeId) = FindUnit(state, unitId);
        if (state.Links.Any(x => x.UnitId == unitId && x.UnitKind == kind))
            throw new RouteLinkingException("unit_already_linked");
        if (state.Links.Any(x => x.ActivityAssignmentId == candidate.AssignmentId))
            throw new RouteLinkingException("activity_already_linked");
        if ((kind == RouteLinkKind.Activity && activityId != candidate.ActivityId) || typeId != candidate.TypeId)
            throw new RouteLinkingException("activity_incompatible");

        var links = state.Links.Append(new RouteUnitLink(state.Assignment.Id, unitId, kind, candidate.AssignmentId)).ToArray();
        var exclusions = state.Exclusions.Where(x => x.ActivityId != candidate.ActivityId).ToArray();
        return state with { Links = Array.AsReadOnly(links), Exclusions = Array.AsReadOnly(exclusions) };
    }

    public RouteLinkingState Unlink(RouteLinkingState state, Guid unitId, ExistingActivityCandidate candidate,
        Guid actorId, DateTimeOffset now)
    {
        Validate(state, candidate);
        if (actorId == Guid.Empty) throw new RouteLinkingException("invalid_input");
        var (kind, activityId, typeId) = FindUnit(state, unitId);
        var link = state.Links.SingleOrDefault(x => x.UnitId == unitId && x.UnitKind == kind);
        if (link is null || link.ActivityAssignmentId != candidate.AssignmentId)
            throw new RouteLinkingException("link_changed");
        if ((kind == RouteLinkKind.Activity && activityId != candidate.ActivityId) || typeId != candidate.TypeId)
            throw new RouteLinkingException("activity_incompatible");
        var links = state.Links.Where(x => x != link).ToArray();
        var exclusions = state.Exclusions.Where(x => x.ActivityId != candidate.ActivityId)
            .Append(new RouteActivityExclusion(state.Assignment.Id, candidate.ActivityId, actorId, now)).ToArray();
        return state with { Links = Array.AsReadOnly(links), Exclusions = Array.AsReadOnly(exclusions) };
    }

    private static (RouteLinkKind Kind, Guid? ActivityId, Guid TypeId) FindUnit(RouteLinkingState state, Guid unitId)
    {
        if (unitId == Guid.Empty) throw new RouteLinkingException("invalid_input");
        var activities = state.Version.Activities.Where(x => x.UnitId == unitId).ToArray();
        var requirements = state.Version.Requirements.Where(x => x.UnitId == unitId).ToArray();
        if (activities.Length + requirements.Length == 0) throw new RouteLinkingException("unit_not_found");
        if (activities.Length + requirements.Length != 1) throw new RouteLinkingException("invalid_route_unit");
        return activities.Length == 1
            ? (RouteLinkKind.Activity, activities[0].ActivityId, activities[0].TypeId)
            : (RouteLinkKind.Requirement, null, requirements[0].TypeId);
    }

    private static void Validate(RouteLinkingState state, ExistingActivityCandidate candidate)
    {
        if (state is null || state.Assignment is null || state.Version is null || state.Links is null ||
            state.Exclusions is null || state.Version.Activities is null || state.Version.Requirements is null ||
            candidate is null || candidate.AssignmentId == Guid.Empty || candidate.ActivityId == Guid.Empty ||
            candidate.TypeId == Guid.Empty || candidate.StudentId == Guid.Empty)
            throw new RouteLinkingException("invalid_input");
        if (state.Assignment.Status != RouteAssignmentStatus.Active) throw new RouteLinkingException("route_not_active");
        if (state.Assignment.RouteVersionId != state.Version.VersionId) throw new RouteLinkingException("version_mismatch");
        if (candidate.StudentId != state.Assignment.StudentId) throw new RouteLinkingException("business_mismatch");
        if (!candidate.IsActive) throw new RouteLinkingException("activity_inactive");
        if (state.Links.Any(x => x is null || x.RouteAssignmentId != state.Assignment.Id) ||
            state.Exclusions.Any(x => x is null || x.RouteAssignmentId != state.Assignment.Id) ||
            state.Version.Activities.Any(x => x is null || x.RouteVersionId != state.Version.VersionId) ||
            state.Version.Requirements.Any(x => x is null || x.RouteVersionId != state.Version.VersionId) ||
            state.Links.Any(x => x.UnitKind == RouteLinkKind.Activity
                ? !state.Version.Activities.Any(unit => unit.UnitId == x.UnitId)
                : !state.Version.Requirements.Any(unit => unit.UnitId == x.UnitId)) ||
            state.Links.GroupBy(x => (x.UnitKind, x.UnitId)).Any(x => x.Count() > 1) ||
            state.Links.GroupBy(x => x.ActivityAssignmentId).Any(x => x.Count() > 1) ||
            state.Exclusions.GroupBy(x => x.ActivityId).Any(x => x.Count() > 1))
            throw new RouteLinkingException("invalid_route_state");
    }
}
