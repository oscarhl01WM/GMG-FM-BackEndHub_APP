using Hub.Business.Activities;
using Hub.Business.Authorization;
using Hub.Business.Identity;
using Hub.Business.Routes;
using Hub.Business.Students;
using Hub.Models.Students;

namespace Hub.Business.RouteAssignments;

public sealed record RouteReviewRequest(Guid ActorId, Guid SelectionId, Guid SelectionRevision,
    Guid RouteVersionId, IReadOnlyList<Guid> ExcludedActivityIds);
public sealed record ReviewActivityView(Guid UnitId, Guid ActivityId, string Name, string TypeName,
    DateTimeOffset? CatalogDate, string? PresentationLabel, bool WasAssigned, string Disposition);
public sealed record ReviewRequirementView(Guid UnitId, string TypeName, string Disposition,
    Guid? ActivityId, string? ActivityName, DateTimeOffset? CatalogDate, string? PresentationLabel);
public sealed record ReviewExcludedActivityView(Guid ActivityId, string Name, string TypeName, string? PresentationLabel, bool WasAssigned);
public sealed record ReviewBusinessView(Guid StudentId, string StudentName, bool CanAssign, Guid? CurrentRouteVersionId, string? CurrentRouteName,
    int? CurrentVersionNumber, IReadOnlyList<ReviewActivityView> Activities, IReadOnlyList<ReviewRequirementView> Requirements,
    IReadOnlyList<ReviewExcludedActivityView> ExcludedActivities);
public sealed record ReviewOmission(Guid StudentId, string Code, string? StudentName = null);
public sealed record RouteAssignmentReviewView(Guid? PreviewId, string RouteName, int VersionNumber,
    IReadOnlyList<ReviewBusinessView> Businesses, IReadOnlyList<ReviewOmission> Omissions,
    StudentDataStatus? DataStatus = null);

/// <summary>Calcula revisiones por negocio sin crear asignaciones y conserva su identidad para confirmar.</summary>
public sealed class RouteAssignmentReviewService(
    IRouteSelectionStore selections, IRoutePreviewRepository previews, IRouteStore routes,
    IRouteAssignmentVersionSource versions, IRouteAssignmentCatalogSource catalog,
    IExistingActivityAssignmentSource assignments, IActivityCatalogRepository activityDetails,
    IEnumerable<IAssignmentBusinessContextSource> businessSources,
    IStudentRouteQuery studentRoutes, IStudentDirectoryRepository students, StudentCacheService cache,
    IRouteAssignmentPreviewAuthorizer mutationAccess, BusinessAuthorizationService authorization,
    RouteMatchingService matcher, IClock clock)
{
    public async Task<RouteAssignmentReviewView> CreateAsync(RouteReviewRequest request, CancellationToken token)
    {
        if (request is null || request.ActorId == Guid.Empty || request.SelectionId == Guid.Empty ||
            request.SelectionRevision == Guid.Empty || request.RouteVersionId == Guid.Empty ||
            request.ExcludedActivityIds is null || request.ExcludedActivityIds.Contains(Guid.Empty))
            throw new RoutePreviewException("invalid_input");
        var providers = businessSources.ToArray();
        if (providers.Length != 1) throw new RoutePreviewException("dependency_unavailable");
        var selection = await selections.FindForActorAsync(request.ActorId, request.SelectionId, token);
        if (selection is null) throw new RoutePreviewException("selection_unavailable");
        if (selection.Revision != request.SelectionRevision) throw new RoutePreviewException("selection_changed");
        var selected = selection.SelectedIds.OrderBy(x => x).ToArray();
        if (selected.Length == 0) throw new RoutePreviewException("invalid_input");
        var route = await routes.FindAsync(request.RouteVersionId, token) ?? throw new RoutePreviewException("route_not_found");
        var concreteIds = route.Activities.Select(x => x.ActivityId).ToHashSet();
        var previewService = new RoutePreviewService(providers[0], new ReadPreviewAuthorizer(authorization), versions,
            catalog, assignments, matcher);
        var drafts = new List<RoutePreviewDraft>();
        var omissions = new List<ReviewOmission>();
        var existingByStudent = new Dictionary<Guid, ExistingAssignmentsSnapshot>();
        var currentByStudent = new Dictionary<Guid, StudentRouteView?>();
        var editable = new Dictionary<Guid, bool>();
        var names = new Dictionary<Guid, string>();
        DateTimeOffset? oldest = null;
        foreach (var studentId in selected)
        {
            try
            {
                var business = await providers[0].FindCurrentAsync(request.ActorId, studentId, token)
                    ?? throw new RoutePreviewException("business_unavailable");
                if (business.StudentId != studentId || string.IsNullOrWhiteSpace(business.Revision) ||
                    business.State == BusinessLifecycleState.Unknown)
                    throw new RoutePreviewException("business_unavailable");
                if (business.State != BusinessLifecycleState.Active) throw new RoutePreviewException("business_ineligible");
                oldest = Earliest(oldest, business.OldestAffectedAtUtc);
                var current = await studentRoutes.FindAsync(request.ActorId, studentId, token);
                if (current.Code != "ok") { omissions.Add(new(studentId, current.Code)); continue; }
                var reference = await students.FindAsync(studentId, token) ?? throw new RoutePreviewException("business_unavailable");
                var cached = await cache.ReadAsync([studentId], token, StudentCacheReadScope.Contact);
                if (cached.Pending || cached.Unavailable || !cached.Profiles.TryGetValue(studentId, out var profile) ||
                    !reference.MatchesCache(profile) || profile.DealState != StudentCacheComponentState.Available)
                    throw new RoutePreviewException("business_unavailable");
                oldest = Earliest(oldest, cached.OldestAffectedAtUtc);
                var name = string.Join(" ", new[] { profile.FirstName?.Trim(), profile.LastName?.Trim() }.Where(x => !string.IsNullOrWhiteSpace(x)));
                names[studentId] = string.IsNullOrWhiteSpace(name) ? "Sin nombre" : name;
                var canAssign = await mutationAccess.CanReviewAsync(request.ActorId, business, token);
                var existing = await assignments.FindActiveAsync(studentId, token);
                var allowed = concreteIds.Concat(existing.Assignments.Select(x => x.ActivityId)).ToHashSet();
                var excluded = request.ExcludedActivityIds.Where(allowed.Contains).Distinct().ToArray();
                var draft = await previewService.PreviewAsync(new(request.ActorId, studentId, route.VersionId, excluded), token);
                if (!string.Equals(business.Revision, draft.BusinessRevision, StringComparison.Ordinal))
                    throw new RoutePreviewException("business_changed");
                if (!string.Equals(existing.Revision, draft.AssignmentsRevision, StringComparison.Ordinal))
                    throw new RoutePreviewException("business_changed");
                draft = draft with { HasReviewedRoute = true, ReviewedRouteAssignmentId = current.Route?.RouteAssignmentId,
                    ReviewedRouteAssignmentRevision = current.Route?.Version };
                if (draft.RouteRevision != route.Version) throw new RoutePreviewException("route_changed");
                drafts.Add(draft); existingByStudent.Add(studentId, existing); currentByStudent.Add(studentId, current.Route);
                editable.Add(studentId, canAssign);
            }
            catch (RoutePreviewException error) when (!IsGlobal(error.Code)) { omissions.Add(new(studentId, error.Code, names.GetValueOrDefault(studentId))); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (RoutePreviewException) { throw; }
            catch (Exception) { omissions.Add(new(studentId, "dependency_unavailable", names.GetValueOrDefault(studentId))); }
        }
        var allowedExclusions = concreteIds.Concat(existingByStudent.Values.SelectMany(x => x.Assignments.Select(a => a.ActivityId))).ToHashSet();
        if (request.ExcludedActivityIds.Any(x => !allowedExclusions.Contains(x))) throw new RoutePreviewException("invalid_input");
        var activityIds = route.Activities.Select(x => x.ActivityId)
            .Concat(drafts.SelectMany(x => x.Match.Units.Where(u => u.ActivityId.HasValue).Select(u => u.ActivityId!.Value)))
            .Concat(drafts.SelectMany(x => x.ExcludedActivityIds))
            .Distinct().OrderBy(x => x).ToArray();
        var details = new Dictionary<Guid, ActivityDetail>();
        foreach (var id in activityIds)
            details[id] = await activityDetails.FindAsync(id, token) ?? throw new RoutePreviewException("catalog_unavailable");
        var labels = new Dictionary<Guid, string>();
        foreach (var group in details.Values.GroupBy(x => (x.Name, x.TypeId)).Where(x => x.Count() > 1))
        {
            var ordered = group.OrderBy(x => x.Id.ToString("D"), StringComparer.Ordinal).ToArray();
            for (var i = 0; i < ordered.Length; i++) labels[ordered[i].Id] = $"Opción {i + 1}";
        }
        var output = new List<ReviewBusinessView>();
        foreach (var draft in drafts)
        {
            var existing = existingByStudent[draft.StudentId].Assignments;
            var current = currentByStudent[draft.StudentId];
            var concrete = route.Activities.OrderBy(x => x.Position).Select(unit =>
            {
                var proposal = draft.Match.Units.Single(x => x.UnitId == unit.ElementId && x.Kind == RouteUnitKind.Activity);
                var detail = details[unit.ActivityId];
                return new ReviewActivityView(unit.ElementId, unit.ActivityId, unit.Name, detail.TypeName, detail.CreatedAt,
                    labels.GetValueOrDefault(unit.ActivityId), existing.Any(x => x.ActivityId == unit.ActivityId),
                    draft.ExcludedActivityIds.Contains(unit.ActivityId) ? "excluded" : Disposition(proposal.Disposition));
            }).ToArray();
            var requirements = route.Requirements.OrderBy(x => x.Position).Select(unit =>
            {
                var proposal = draft.Match.Units.Single(x => x.UnitId == unit.ElementId && x.Kind == RouteUnitKind.Requirement);
                var detail = proposal.ActivityId.HasValue ? details[proposal.ActivityId.Value] : null;
                return new ReviewRequirementView(unit.ElementId, unit.Name, Disposition(proposal.Disposition), proposal.ActivityId,
                    detail?.Name, detail?.CreatedAt, proposal.ActivityId.HasValue ? labels.GetValueOrDefault(proposal.ActivityId.Value) : null);
            }).ToArray();
            var excludedActivities = draft.ExcludedActivityIds.Where(id => !concreteIds.Contains(id)).Select(id =>
            {
                var detail = details[id];
                return new ReviewExcludedActivityView(id, detail.Name, detail.TypeName, labels.GetValueOrDefault(id),
                    existing.Any(x => x.ActivityId == id));
            }).ToArray();
            output.Add(new(draft.StudentId, names[draft.StudentId], editable[draft.StudentId], current?.RouteVersionId, current?.Name, current?.VersionNumber, concrete, requirements, excludedActivities));
        }
        Guid? previewId = null;
        if (drafts.Count + omissions.Count > 0)
        {
            previewId = Guid.NewGuid();
            await previews.CreateWithOmissionsAsync(previewId.Value, request.ActorId, route.VersionId, drafts,
                omissions.Select(x => new RoutePreviewOmission(x.StudentId, x.Code)).ToArray(), clock.UtcNow, token);
        }
        return new(previewId, route.Name, route.VersionNumber, output, omissions, new(false, oldest is not null, oldest));
    }

    private static string Disposition(RouteUnitDisposition value) => value switch
    { RouteUnitDisposition.Create => "create", RouteUnitDisposition.Reuse => "reuse", _ => "pending" };
    private static DateTimeOffset? Earliest(DateTimeOffset? first, DateTimeOffset? second) =>
        first is null ? second : second is null ? first : first < second ? first : second;
    private static bool IsGlobal(string code) => code is "route_changed" or "route_not_found" or "route_inactive" or
        "empty_route" or "duplicate_route_activity" or "route_activity_hidden" or "activity_configuration_invalid" or "catalog_unavailable";

    private sealed class ReadPreviewAuthorizer(BusinessAuthorizationService authorization) : IRouteAssignmentPreviewAuthorizer
    {
        public async Task<bool> CanReviewAsync(Guid actorId, AssignmentBusinessContext context, CancellationToken token) =>
            (await authorization.AuthorizeAsync(new(actorId, ProtectedBusinessAction.Read, context.StudentId,
                context.State, context.OwnerAccountId, null, "Student"), token)).Allowed;
    }
}
