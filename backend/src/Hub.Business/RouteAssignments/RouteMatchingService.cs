using System.Collections.ObjectModel;

namespace Hub.Business.RouteAssignments;

/// <summary>Construye una propuesta determinista sin leer ni modificar fuentes externas.</summary>
public sealed class RouteMatchingService
{
    public RouteMatchResult Match(RouteMatchingInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(input.Activities);
        ArgumentNullException.ThrowIfNull(input.Requirements);
        ArgumentNullException.ThrowIfNull(input.Candidates);
        ArgumentNullException.ThrowIfNull(input.ExcludedActivityIds);
        Validate(input);

        var excluded = input.ExcludedActivityIds.ToHashSet();
        var candidates = input.Candidates.Where(x => x.IsActive && !excluded.Contains(x.ActivityId)).ToArray();
        var proposals = new List<RouteUnitProposal>();

        foreach (var unit in input.Activities.OrderBy(x => x.Position))
        {
            if (excluded.Contains(unit.ActivityId))
            {
                proposals.Add(new(RouteUnitKind.Activity, unit.UnitId, unit.Position, unit.ActivityId, null,
                    RouteUnitDisposition.Pending));
                continue;
            }

            var candidate = candidates.SingleOrDefault(x => x.ActivityId == unit.ActivityId);
            if (candidate is not null && candidate.TypeId != unit.TypeId)
                throw new RouteMatchingException("activity_type_mismatch");
            proposals.Add(new(RouteUnitKind.Activity, unit.UnitId, unit.Position, unit.ActivityId,
                candidate?.AssignmentId, candidate is null ? RouteUnitDisposition.Create : RouteUnitDisposition.Reuse));
        }

        // Los espacios se resuelven manualmente desde la ficha después de asignar la ruta.
        foreach (var unit in input.Requirements.OrderBy(x => x.Position))
            proposals.Add(new(RouteUnitKind.Requirement, unit.UnitId, unit.Position, null, null, RouteUnitDisposition.Pending));

        return new(proposals.AsReadOnly(), new ReadOnlyDictionary<Guid, string>(new Dictionary<Guid, string>()));
    }

    private static void Validate(RouteMatchingInput input)
    {
        if (input.StudentId == Guid.Empty || input.ExcludedActivityIds.Contains(Guid.Empty))
            throw new RouteMatchingException("invalid_input");
        if (input.Activities.Count + input.Requirements.Count == 0)
            throw new RouteMatchingException("empty_route");
        if (input.Activities.Any(x => x is null || x.UnitId == Guid.Empty || x.ActivityId == Guid.Empty ||
            x.TypeId == Guid.Empty || x.Position < 1) ||
            input.Requirements.Any(x => x is null || x.UnitId == Guid.Empty || x.TypeId == Guid.Empty || x.Position < 1))
            throw new RouteMatchingException("invalid_route_unit");
        if (input.Activities.Select(x => x.UnitId).Distinct().Count() != input.Activities.Count ||
            input.Requirements.Select(x => x.UnitId).Distinct().Count() != input.Requirements.Count ||
            input.Activities.Select(x => x.Position).Distinct().Count() != input.Activities.Count ||
            input.Requirements.Select(x => x.Position).Distinct().Count() != input.Requirements.Count)
            throw new RouteMatchingException("invalid_route_unit");
        if (input.Activities.GroupBy(x => x.ActivityId).Any(x => x.Count() > 1))
            throw new RouteMatchingException("duplicate_route_activity");
        if (input.Activities.Any(x => !x.AvailableForSelection))
            throw new RouteMatchingException("route_activity_hidden");
        if (input.Activities.Any(x => !x.HasValidConfiguration))
            throw new RouteMatchingException("activity_configuration_invalid");

        if (input.Candidates.Any(x => x is null || x.AssignmentId == Guid.Empty || x.StudentId == Guid.Empty ||
            x.ActivityId == Guid.Empty || x.TypeId == Guid.Empty))
            throw new RouteMatchingException("invalid_candidate");
        if (input.Candidates.Any(x => x.StudentId != input.StudentId))
            throw new RouteMatchingException("business_mismatch");
        var active = input.Candidates.Where(x => x.IsActive).ToArray();
        if (active.GroupBy(x => x.ActivityId).Any(x => x.Count() > 1) ||
            active.GroupBy(x => x.AssignmentId).Any(x => x.Count() > 1))
            throw new RouteMatchingException("duplicate_active_assignment");
    }
}
