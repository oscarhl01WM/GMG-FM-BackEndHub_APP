using Hub.Models.RouteAssignments;

namespace Hub.Business.RouteAssignments;

public sealed record ManualRouteCandidateInput(ExistingActivityCandidate Assignment, string Name, string TypeName,
    DateTimeOffset? CatalogCreatedAt);
public sealed record ManualRouteCandidateView(Guid ActivityAssignmentId, string Name, string TypeName,
    DateTimeOffset? CatalogCreatedAt, bool IsExcluded, string? PresentationLabel);
public sealed record ManualNewCandidateInput(Guid ActivityId, Guid TypeId, string Name, string TypeName,
    DateTimeOffset? CatalogCreatedAt, string CatalogRevision, bool AvailableForSelection, bool HasValidConfiguration);
public sealed record ManualNewCandidateView(Guid ActivityId, string Name, string TypeName,
    DateTimeOffset? CatalogCreatedAt, string CatalogRevision, string? PresentationLabel);

public sealed class ManualRouteCandidateException(string code) : Exception(code)
{
    public string Code { get; } = code;
}

/// <summary>Filtra un conjunto completo de candidatas autoritativas antes de paginarlo.</summary>
/// <remarks>El llamador debe verificar actor, negocio y revisión de las fuentes; no consulta ni modifica CRM.</remarks>
public sealed class ManualRouteLinkCandidatePolicy
{
    public IReadOnlyList<ManualRouteCandidateView> Find(Guid actorId, bool? authorized, RouteLinkingState state,
        Guid unitId, IReadOnlyList<ManualRouteCandidateInput> candidates)
    {
        if (actorId == Guid.Empty) throw new ManualRouteCandidateException("permission_denied");
        if (authorized is null) throw new ManualRouteCandidateException("authorization_unavailable");
        if (authorized != true) throw new ManualRouteCandidateException("permission_denied");
        if (state is null || state.Assignment is null || state.Version is null || state.Links is null ||
            state.Exclusions is null || state.Version.Activities is null || state.Version.Requirements is null ||
            candidates is null || unitId == Guid.Empty) throw new ManualRouteCandidateException("invalid_input");
        if (state.Assignment.Status != RouteAssignmentStatus.Active) throw new ManualRouteCandidateException("route_not_active");
        if (state.Assignment.RouteVersionId != state.Version.VersionId) throw new ManualRouteCandidateException("version_mismatch");
        if (state.Version.Activities.Any(x => x is null || x.RouteVersionId != state.Version.VersionId) ||
            state.Version.Requirements.Any(x => x is null || x.RouteVersionId != state.Version.VersionId) ||
            state.Links.Any(x => x is null || x.RouteAssignmentId != state.Assignment.Id) ||
            state.Exclusions.Any(x => x is null || x.RouteAssignmentId != state.Assignment.Id) ||
            state.Links.Any(x => x.UnitKind == RouteLinkKind.Activity
                ? !state.Version.Activities.Any(unit => unit.UnitId == x.UnitId)
                : !state.Version.Requirements.Any(unit => unit.UnitId == x.UnitId)) ||
            state.Links.GroupBy(x => (x.UnitKind, x.UnitId)).Any(x => x.Count() > 1) ||
            state.Links.GroupBy(x => x.ActivityAssignmentId).Any(x => x.Count() > 1) ||
            state.Exclusions.GroupBy(x => x.ActivityId).Any(x => x.Count() > 1))
            throw new ManualRouteCandidateException("invalid_route_state");

        var activities = state.Version.Activities.Where(x => x.UnitId == unitId).ToArray();
        var requirements = state.Version.Requirements.Where(x => x.UnitId == unitId).ToArray();
        if (activities.Length + requirements.Length == 0) throw new ManualRouteCandidateException("unit_not_found");
        if (activities.Length + requirements.Length != 1) throw new ManualRouteCandidateException("invalid_route_unit");
        var kind = activities.Length == 1 ? RouteLinkKind.Activity : RouteLinkKind.Requirement;
        if (state.Links.Any(x => x.UnitId == unitId && x.UnitKind == kind)) throw new ManualRouteCandidateException("unit_already_linked");
        if (candidates.Any(x => x is null || x.Assignment is null || x.Assignment.AssignmentId == Guid.Empty ||
            x.Assignment.StudentId == Guid.Empty || x.Assignment.ActivityId == Guid.Empty || x.Assignment.TypeId == Guid.Empty ||
            string.IsNullOrWhiteSpace(x.Name) || string.IsNullOrWhiteSpace(x.TypeName)))
            throw new ManualRouteCandidateException("source_unavailable");
        if (candidates.Any(x => x.Assignment.StudentId != state.Assignment.StudentId))
            throw new ManualRouteCandidateException("business_mismatch");
        if (candidates.GroupBy(x => x.Assignment.AssignmentId).Any(x => x.Count() > 1) ||
            candidates.Where(x => x.Assignment.IsActive).GroupBy(x => x.Assignment.ActivityId).Any(x => x.Count() > 1))
            throw new ManualRouteCandidateException("duplicate_active_assignment");

        var linked = state.Links.Select(x => x.ActivityAssignmentId).ToHashSet();
        var excluded = state.Exclusions.Select(x => x.ActivityId).ToHashSet();
        var pendingConcrete = state.Version.Activities.Where(unit => !state.Links.Any(link =>
            link.UnitKind == RouteLinkKind.Activity && link.UnitId == unit.UnitId)).Select(unit => unit.ActivityId).ToHashSet();
        var eligible = candidates.Where(x => x.Assignment.IsActive && !linked.Contains(x.Assignment.AssignmentId) &&
            (activities.Length == 1
                ? x.Assignment.ActivityId == activities[0].ActivityId && x.Assignment.TypeId == activities[0].TypeId
                : x.Assignment.TypeId == requirements[0].TypeId && !pendingConcrete.Contains(x.Assignment.ActivityId))).ToArray();
        var labels = new Dictionary<Guid, string>();
        foreach (var group in eligible.GroupBy(x => (x.Name, x.Assignment.TypeId)).Where(x => x.Count() > 1))
        {
            var ordered = group.OrderBy(x => x.Assignment.ActivityId.ToString("D"), StringComparer.Ordinal).ToArray();
            for (var index = 0; index < ordered.Length; index++) labels[ordered[index].Assignment.AssignmentId] = $"Opción {index + 1}";
        }
        return Array.AsReadOnly(eligible.OrderBy(x => x.Name, StringComparer.Ordinal).ThenBy(x => x.TypeName, StringComparer.Ordinal)
            .ThenBy(x => x.Assignment.ActivityId.ToString("D"), StringComparer.Ordinal)
            .Select(x => new ManualRouteCandidateView(x.Assignment.AssignmentId, x.Name, x.TypeName, x.CatalogCreatedAt,
                excluded.Contains(x.Assignment.ActivityId), labels.GetValueOrDefault(x.Assignment.AssignmentId))).ToArray());
    }

    /// <summary>Ofrece solo actividades nuevas compatibles con un espacio reservado pendiente.</summary>
    public IReadOnlyList<ManualNewCandidateView> FindNew(Guid actorId, bool? authorized, RouteLinkingState state, Guid unitId,
        IReadOnlyList<ManualNewCandidateInput> catalog, IReadOnlyCollection<Guid> previouslyAssignedActivityIds)
    {
        _ = Find(actorId, authorized, state, unitId, []);
        if (catalog is null || previouslyAssignedActivityIds is null || previouslyAssignedActivityIds.Contains(Guid.Empty) ||
            catalog.Any(x => x is null || x.ActivityId == Guid.Empty || x.TypeId == Guid.Empty ||
                string.IsNullOrWhiteSpace(x.Name) || string.IsNullOrWhiteSpace(x.TypeName) || string.IsNullOrWhiteSpace(x.CatalogRevision)) ||
            catalog.GroupBy(x => x.ActivityId).Any(x => x.Count() > 1))
            throw new ManualRouteCandidateException("source_unavailable");
        var requirement = state.Version.Requirements.SingleOrDefault(x => x.UnitId == unitId);
        if (requirement is null) return [];
        var previous = previouslyAssignedActivityIds.ToHashSet();
        var pendingConcrete = state.Version.Activities.Where(unit => !state.Links.Any(link =>
            link.UnitKind == RouteLinkKind.Activity && link.UnitId == unit.UnitId)).Select(unit => unit.ActivityId).ToHashSet();
        var eligible = catalog.Where(x => x.TypeId == requirement.TypeId && x.AvailableForSelection && x.HasValidConfiguration &&
            !previous.Contains(x.ActivityId) && !pendingConcrete.Contains(x.ActivityId)).ToArray();
        var labels = new Dictionary<Guid, string>();
        foreach (var group in eligible.GroupBy(x => (x.Name, x.TypeId)).Where(x => x.Count() > 1))
        {
            var ordered = group.OrderBy(x => x.ActivityId.ToString("D"), StringComparer.Ordinal).ToArray();
            for (var index = 0; index < ordered.Length; index++) labels[ordered[index].ActivityId] = $"Opción {index + 1}";
        }
        return Array.AsReadOnly(eligible.OrderBy(x => x.Name, StringComparer.Ordinal).ThenBy(x => x.TypeName, StringComparer.Ordinal)
            .ThenBy(x => x.ActivityId.ToString("D"), StringComparer.Ordinal)
            .Select(x => new ManualNewCandidateView(x.ActivityId, x.Name, x.TypeName, x.CatalogCreatedAt, x.CatalogRevision,
                labels.GetValueOrDefault(x.ActivityId))).ToArray());
    }
}
