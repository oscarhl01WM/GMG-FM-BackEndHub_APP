namespace Hub.Business.RouteAssignments;

/// <summary>Resuelve aprobación únicamente para candidatas que pueden ocupar un espacio reservado.</summary>
public static class RouteApprovalResolver
{
    public static async Task<ExistingActivityCandidate[]> ResolveAsync(Guid studentId,
        IReadOnlyList<ConcreteRouteUnit> activities, IReadOnlyList<RouteRequirementUnit> requirements,
        IReadOnlyList<ExistingActivityCandidate> active, IReadOnlyCollection<Guid> exclusions,
        IEnumerable<ITransactionalActivityApprovalSource>? sources, CancellationToken token)
    {
        var candidates = active.Select(x => x with { Approval = null }).ToArray();
        var excluded = exclusions.ToHashSet();
        var concrete = activities.Where(x => !excluded.Contains(x.ActivityId)).Select(x => x.ActivityId).ToHashSet();
        var types = requirements.Select(x => x.TypeId).ToHashSet();
        var ids = candidates.Where(x => x.IsActive && !excluded.Contains(x.ActivityId) &&
            !concrete.Contains(x.ActivityId) && types.Contains(x.TypeId)).Select(x => x.AssignmentId).Distinct().ToArray();
        if (ids.Length == 0) return candidates;
        var providers = sources?.ToArray() ?? [];
        if (providers.Length != 1) throw new RouteMatchingException("approval_unavailable");
        IReadOnlyList<ActivityResultStatus> states;
        try { states = await providers[0].FindAsync(studentId, ids, token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { throw new RouteMatchingException("approval_unavailable"); }
        if (states is null || states.Count != ids.Length || states.Any(x => x is null || string.IsNullOrWhiteSpace(x.Revision)) ||
            states.Select(x => x.ActivityAssignmentId).Distinct().Count() != states.Count ||
            !states.Select(x => x.ActivityAssignmentId).ToHashSet().SetEquals(ids))
            throw new RouteMatchingException("approval_unavailable");
        var byAssignment = states.ToDictionary(x => x.ActivityAssignmentId);
        return candidates.Select(x => byAssignment.TryGetValue(x.AssignmentId, out var state)
            ? x with { Approval = new(state.IsApproved, state.Revision) } : x).ToArray();
    }
}
