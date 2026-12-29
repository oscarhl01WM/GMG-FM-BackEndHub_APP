using System.Collections.ObjectModel;
using Hub.Business.Authorization;

namespace Hub.Business.RouteAssignments;

public sealed record RoutePreviewRequest(Guid ActorId, Guid StudentId, Guid RouteVersionId, IReadOnlyCollection<Guid> ExcludedActivityIds);

/// <summary>Propuesta en memoria; sus revisiones deben validarse de nuevo antes de confirmar.</summary>
public sealed record RoutePreviewDraft(
    Guid ActorId, Guid StudentId, Guid RouteVersionId, string RouteRevision, string BusinessRevision,
    string AssignmentsRevision, IReadOnlyDictionary<Guid, string> CatalogRevisions, RouteMatchResult Match,
    IReadOnlyList<Guid> ExcludedActivityIds,
    bool HasReviewedRoute = false, Guid? ReviewedRouteAssignmentId = null, string? ReviewedRouteAssignmentRevision = null)
{
    private IReadOnlyDictionary<Guid, string> catalogRevisions =
        new ReadOnlyDictionary<Guid, string>(new Dictionary<Guid, string>(CatalogRevisions));
    private IReadOnlyList<Guid> exclusions = Array.AsReadOnly(ExcludedActivityIds.ToArray());
    public IReadOnlyDictionary<Guid, string> CatalogRevisions
    { get => catalogRevisions; init => catalogRevisions = new ReadOnlyDictionary<Guid, string>(new Dictionary<Guid, string>(value)); }
    public IReadOnlyList<Guid> ExcludedActivityIds { get => exclusions; init => exclusions = Array.AsReadOnly(value.ToArray()); }
}

public sealed class RoutePreviewException(string code) : Exception(code)
{
    public string Code { get; } = code;
}

/// <summary>Revisión de solo lectura. No persiste borradores ni asignaciones.</summary>
public sealed class RoutePreviewService(
    IAssignmentBusinessContextSource businesses,
    IRouteAssignmentPreviewAuthorizer authorizer,
    IRouteAssignmentVersionSource versions,
    IRouteAssignmentCatalogSource catalog,
    IExistingActivityAssignmentSource assignments,
    RouteMatchingService matcher)
{
    public async Task<RoutePreviewDraft> PreviewAsync(RoutePreviewRequest request, CancellationToken cancellationToken)
    {
        try { return await BuildAsync(request, cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (RoutePreviewException) { throw; }
        catch (RouteMatchingException ex) { throw new RoutePreviewException(ex.Code); }
        catch (Exception) { throw new RoutePreviewException("dependency_unavailable"); }
    }

    private async Task<RoutePreviewDraft> BuildAsync(RoutePreviewRequest request, CancellationToken token)
    {
        if (request is null || request.ActorId == Guid.Empty || request.StudentId == Guid.Empty ||
            request.RouteVersionId == Guid.Empty || request.ExcludedActivityIds is null || request.ExcludedActivityIds.Contains(Guid.Empty))
            throw new RoutePreviewException("invalid_input");

        // Fijar la selección antes de la primera consulta asíncrona.
        var excludedActivityIds = Array.AsReadOnly(request.ExcludedActivityIds.Distinct().ToArray());
        request = request with { ExcludedActivityIds = excludedActivityIds };

        var business = await businesses.FindCurrentAsync(request.ActorId, request.StudentId, token);
        if (business is null || business.StudentId != request.StudentId || string.IsNullOrWhiteSpace(business.Revision) ||
            business.State == BusinessLifecycleState.Unknown)
            throw new RoutePreviewException("business_unavailable");
        if (business.State != BusinessLifecycleState.Active)
            throw new RoutePreviewException("business_ineligible");
        if (!await authorizer.CanReviewAsync(request.ActorId, business, token))
            throw new RoutePreviewException("permission_denied");

        var route = await versions.FindAsync(request.RouteVersionId, token);
        if (route is null) throw new RoutePreviewException("route_not_found");
        if (route.VersionId != request.RouteVersionId || route.RouteId == Guid.Empty || route.VersionNumber < 1 ||
            string.IsNullOrWhiteSpace(route.Version) || route.Activities is null || route.Requirements is null)
            throw new RoutePreviewException("route_unavailable");
        if (!route.IsActive) throw new RoutePreviewException("route_inactive");
        if (route.Activities.Count + route.Requirements.Count == 0) throw new RoutePreviewException("empty_route");
        if (route.Activities.Any(x => x is null || x.RouteVersionId != route.VersionId) ||
            route.Requirements.Any(x => x is null || x.RouteVersionId != route.VersionId))
            throw new RoutePreviewException("invalid_route_unit");
        if (route.Activities.GroupBy(x => x.ActivityId).Any(x => x.Count() > 1))
            throw new RoutePreviewException("duplicate_route_activity");

        var catalogRevisions = new Dictionary<Guid, string>();
        var units = route.Activities.ToArray();
        if (units.Length > 0)
        {
            var entries = await catalog.FindAsync(units.Select(x => x.ActivityId).ToArray(), token);
            if (entries is null || entries.Any(x => x is null) || entries.Count != units.Length ||
                entries.GroupBy(x => x.ActivityId).Any(x => x.Count() != 1))
                throw new RoutePreviewException("catalog_unavailable");
            var byId = entries.ToDictionary(x => x.ActivityId);
            for (var i = 0; i < units.Length; i++)
            {
                var unit = units[i];
                if (!byId.TryGetValue(unit.ActivityId, out var entry) || string.IsNullOrWhiteSpace(entry.Revision))
                    throw new RoutePreviewException("catalog_unavailable");
                if (entry.TypeId != unit.TypeId) throw new RoutePreviewException("activity_type_mismatch");
                if (!entry.AvailableForSelection) throw new RoutePreviewException("route_activity_hidden");
                if (!entry.HasValidConfiguration) throw new RoutePreviewException("activity_configuration_invalid");
                catalogRevisions.Add(entry.ActivityId, entry.Revision);
                units[i] = unit with { AvailableForSelection = entry.AvailableForSelection, HasValidConfiguration = entry.HasValidConfiguration };
            }
        }

        // Rechazar estructura inválida antes de consultar asignaciones o resultados.
        matcher.Match(new(request.StudentId, units, route.Requirements, [], request.ExcludedActivityIds));

        var snapshot = await assignments.FindActiveAsync(request.StudentId, token);
        if (snapshot is null || snapshot.StudentId != request.StudentId || snapshot.Assignments is null ||
            string.IsNullOrWhiteSpace(snapshot.Revision)) throw new RoutePreviewException("assignments_unavailable");
        if (snapshot.Assignments.Any(x => x is null || x.StudentId != request.StudentId))
            throw new RoutePreviewException("business_mismatch");
        var match = matcher.Match(new(request.StudentId, units, route.Requirements, snapshot.Assignments, request.ExcludedActivityIds));
        return new(request.ActorId, request.StudentId, route.VersionId, route.Version, business.Revision, snapshot.Revision,
            new ReadOnlyDictionary<Guid, string>(catalogRevisions), match, excludedActivityIds);
    }
}
