namespace Hub.Business.DirectActivityAssignments;

/// <summary>Conserva activas, atiende concretas y después reparte espacios entre nuevas por orden visible.</summary>
public sealed class DirectActivityAssignmentPlanner
{
    public IReadOnlyList<DirectProposedActivity> Plan(DirectAssignmentState state, IReadOnlyList<DirectCatalogActivity> selected)
    {
        var active = state.Assignments.ToDictionary(x => x.ActivityId);
        var units = state.Units.ToDictionary(x => x.UnitId);
        var occupied = state.Assignments.Where(x => x.UnitId.HasValue).Select(x => x.UnitId!.Value).ToHashSet();
        var planned = new Dictionary<Guid, DirectAssignmentUnit>();
        if (state.CurrentRoute is not null)
        {
            foreach (var activity in selected.Where(x => !active.ContainsKey(x.Detail.Id) && !state.Exclusions.Contains(x.Detail.Id)))
            {
                var unit = state.Units.Where(x => x.Kind == "activity" && x.ActivityId == activity.Detail.Id &&
                    x.TypeId == activity.Detail.TypeId && !occupied.Contains(x.UnitId)).OrderBy(x => x.Position).ThenBy(x => x.UnitId).FirstOrDefault();
                if (unit is not null) { planned.Add(activity.Detail.Id, unit); occupied.Add(unit.UnitId); }
            }
            foreach (var activity in selected.Where(x => !active.ContainsKey(x.Detail.Id) && !planned.ContainsKey(x.Detail.Id) && !state.Exclusions.Contains(x.Detail.Id)))
            {
                // La unidad ya guardada sigue siendo válida aunque el tipo deje de ofrecer nuevos espacios.
                var unit = state.Units.Where(x => x.Kind == "requirement" && x.TypeId == activity.Detail.TypeId && !occupied.Contains(x.UnitId))
                    .OrderBy(x => x.Position).ThenBy(x => x.UnitId).FirstOrDefault();
                if (unit is not null) { planned.Add(activity.Detail.Id, unit); occupied.Add(unit.UnitId); }
            }
        }
        return selected.Select((activity, index) =>
        {
            var existing = active.GetValueOrDefault(activity.Detail.Id);
            var unit = existing?.UnitId is Guid unitId ? units.GetValueOrDefault(unitId) :
                existing is null ? planned.GetValueOrDefault(activity.Detail.Id) : null;
            if (existing?.UnitId is not null && unit is null) throw new DirectAssignmentException("source_unavailable", DirectFailureScope.Shared);
            return new DirectProposedActivity(activity.Detail.Id, index + 1, existing is null ? "create" : "already_assigned",
                existing?.AssignmentId, unit is not null ? "route" : state.CurrentRoute is null ? "without_route" : "extra",
                unit is null ? null : new(unit.UnitId, unit.Kind, unit.Name));
        }).ToArray();
    }
}
