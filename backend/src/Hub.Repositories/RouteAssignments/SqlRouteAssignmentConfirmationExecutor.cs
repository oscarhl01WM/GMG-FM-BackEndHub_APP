using System.Collections.ObjectModel;
using Hub.Business.Activities;
using Hub.Business.Authorization;
using Hub.Business.Identity;
using Hub.Business.RouteAssignments;
using Hub.Models.RouteAssignments;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hub.Repositories.RouteAssignments;

/// <summary>Confirma una ruta individual usando las fuentes locales y una transacción por negocio.</summary>
/// <remarks>El contexto CRM se obtiene antes; la selección que requiere aprobación falla cerrada hasta disponer de su fuente.</remarks>
public sealed class SqlRouteAssignmentConfirmationExecutor(
    HubDbContext db,
    IRouteAssignmentMutationAuthorizer authorization,
    IRouteAssignmentOperationRepository operations,
    IRoutePreviewRepository previews,
    IRouteVersionLock versionLock,
    IRouteAssignmentVersionSource versions,
    IRouteAssignmentCatalogSource catalog,
    IActivityCatalogRepository activityDetails,
    IExistingActivityAssignmentSource assignments,
    IRouteAssignmentRepository assignmentWriter,
    RouteMatchingService matcher,
    RouteConfirmationPlanBuilder planBuilder,
    ActivityAssignmentSnapshotFactory snapshotFactory,
    IClock clock,
    IEnumerable<ITransactionalActivityApprovalSource>? approvalSources = null) : IRouteAssignmentConfirmationExecutor
{
    public async Task<RouteConfirmationResult> ConfirmAsync(RouteConfirmationRequest request,
        AssignmentBusinessContext business, CancellationToken cancellationToken)
    {
        if (request is null || business is null || request.ActorId == Guid.Empty || request.PreviewId == Guid.Empty ||
            business.StudentId == Guid.Empty || string.IsNullOrWhiteSpace(request.IdempotencyKey) ||
            string.IsNullOrWhiteSpace(business.Revision)) return new(null, "invalid_input");
        var result = await authorization.ExecuteConfirmationAsync(request.ActorId, business,
            new RouteDenialOperationRequest(request.PreviewId, request.IdempotencyKey, request.ConfirmReplacement),
            token => ConfirmAuthorizedAsync(request, business, token), cancellationToken);
        if (!result.Decision.Allowed)
            return new(result.DenialOperationId, result.DependenciesUnavailable ||
                result.Decision.ReasonCode == AuthorizationReasonCode.BusinessStateUnavailable
                ? "authorization_unavailable" : "permission_denied");
        return result.Value ?? new RouteConfirmationResult(null, "confirmation_unavailable");
    }

    private async Task<RouteAuthorizedWork<RouteConfirmationResult>> ConfirmAuthorizedAsync(RouteConfirmationRequest request,
        AssignmentBusinessContext business, CancellationToken token)
    {
        var fingerprint = $"v1:{request.PreviewId:D}:{(request.ConfirmReplacement ? "1" : "0")}";
        var operation = await operations.FindForUpdateAsync(request.ActorId, request.IdempotencyKey, token);
        if (operation is not null)
        {
            // No revelar una operación de otra revisión sin volver a autorizar su negocio.
            if (operation.PreviewId != request.PreviewId ||
                operation.Items.All(x => x.StudentId != business.StudentId))
                return Work(null, "operation_unavailable");
            if (!operation.Matches(request.ActorId, request.PreviewId, request.IdempotencyKey, fingerprint))
                return Work(operation.Id, "idempotency_conflict");
            var prior = operation.Items.Single(x => x.StudentId == business.StudentId);
            if (prior.Status != RouteAssignmentOperationItemStatus.Pending)
                return Work(operation.Id, prior.Code!);
        }

        var preview = await previews.FindForUpdateAsync(request.PreviewId, request.ActorId, token);
        if (preview is null || preview.Businesses.All(x => x.StudentId != business.StudentId))
            return Work(null, "review_unavailable");
        if (preview.IsInvalidated) return Work(operation?.Id, "route_changed");
        // Una revisión múltiple solo se procesa si el lote ya fijó su conjunto durable.
        if (operation is null && preview.Businesses.Count != 1) return Work(null, "operation_unavailable");
        var reviewed = preview.Businesses.Single(x => x.StudentId == business.StudentId);
        operation ??= new RouteAssignmentOperation(Guid.NewGuid(), request.PreviewId, request.ActorId,
            request.IdempotencyKey, fingerprint, [business.StudentId]);
        if (!reviewed.HasReviewedRoute)
            return await FinishAsync(operation, business.StudentId, "review_unavailable", false, token);

        try
        {
            await SqlRouteCatalogLocks.AcquireAsync(db, versionLock, reviewed.RouteVersionId,
                reviewed.RouteRevision, reviewed.CatalogRevisions, token);
        }
        catch (RouteCatalogLockException error)
        { return await FinishAsync(operation, business.StudentId, error.Code, IsGlobalConflict(error.Code), token); }

        var student = await db.Students.FromSqlInterpolated(
            $"SELECT * FROM [STUDENT] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {business.StudentId}")
            .AsNoTracking().SingleOrDefaultAsync(token);
        if (student is null) return await FinishAsync(operation, business.StudentId, "business_unavailable", false, token);
        var route = await versions.FindAsync(reviewed.RouteVersionId, token);
        if (route is null) return await FinishAsync(operation, business.StudentId, "route_changed", true, token);
        var entries = await catalog.FindAsync(route.Activities.Select(x => x.ActivityId).ToArray(), token);
        if (entries.Count != route.Activities.Count || entries.GroupBy(x => x.ActivityId).Any(x => x.Count() != 1))
            return await FinishAsync(operation, business.StudentId, "catalog_unavailable", false, token);
        var byId = entries.ToDictionary(x => x.ActivityId);
        if (route.Activities.Any(x => !byId.ContainsKey(x.ActivityId)))
            return await FinishAsync(operation, business.StudentId, "catalog_unavailable", false, token);
        var currentUnits = route.Activities.Select(x => x with
        {
            AvailableForSelection = byId[x.ActivityId].AvailableForSelection,
            HasValidConfiguration = byId[x.ActivityId].HasValidConfiguration
        }).ToArray();
        var active = await assignments.FindActiveAsync(business.StudentId, token);
        if (active.StudentId != business.StudentId)
            return await FinishAsync(operation, business.StudentId, "business_unavailable", false, token);
        ExistingActivityCandidate[] candidates;
        try { candidates = await RouteApprovalResolver.ResolveAsync(business.StudentId, currentUnits, route.Requirements,
            active.Assignments, reviewed.ExcludedActivityIds, approvalSources, token); }
        catch (RouteMatchingException error) { return await FinishAsync(operation, business.StudentId, error.Code, false, token); }
        RouteMatchResult match;
        try { match = matcher.Match(new(business.StudentId, currentUnits, route.Requirements, candidates, reviewed.ExcludedActivityIds)); }
        catch (RouteMatchingException error) { return await FinishAsync(operation, business.StudentId, error.Code, IsGlobalConflict(error.Code), token); }
        var allowedExclusions = currentUnits.Select(x => x.ActivityId).Concat(active.Assignments.Select(x => x.ActivityId)).ToHashSet();
        if (reviewed.ExcludedActivityIds.Any(x => !allowedExclusions.Contains(x)))
            return await FinishAsync(operation, business.StudentId, "review_unavailable", false, token);
        var previous = await db.RouteAssignments.AsNoTracking().SingleOrDefaultAsync(
            x => x.StudentId == business.StudentId && x.Status == (int)RouteAssignmentStatus.Active, token);
        var current = new RoutePreviewDraft(request.ActorId, business.StudentId, route.VersionId, route.Version,
            business.Revision, active.Revision,
            new ReadOnlyDictionary<Guid, string>(entries.ToDictionary(x => x.ActivityId, x => x.Revision)),
            match, reviewed.ExcludedActivityIds, true, previous?.Id,
            previous is null ? null : Convert.ToBase64String(previous.Version));
        var planned = planBuilder.Build(new(request.ActorId, reviewed, current, true, previous?.RouteVersionId, request.ConfirmReplacement));
        if (planned.Plan is null)
            return await FinishAsync(operation, business.StudentId, planned.Code, IsGlobalConflict(planned.Code), token);

        var routeAssignment = new RouteAssignment(Guid.NewGuid(), business.StudentId, route.VersionId, request.ActorId, clock.UtcNow);
        var newActivities = new List<NewActivityAssignment>();
        var links = new List<RouteUnitLink>();
        foreach (var unit in planned.Plan.Units.Where(x => x.Disposition != RouteUnitDisposition.Pending))
        {
            Guid assignmentId;
            if (unit.Disposition == RouteUnitDisposition.Create)
            {
                var detail = await activityDetails.FindAsync(unit.ActivityId!.Value, token)
                    ?? throw new InvalidOperationException("La actividad dejó de estar disponible.");
                var snapshot = snapshotFactory.Create(Guid.NewGuid(), business.StudentId, request.ActorId,
                    detail, planned.Plan.CatalogRevisions[detail.Id], clock.UtcNow);
                newActivities.Add(new NewActivityAssignment(snapshot, detail.TypeId));
                assignmentId = snapshot.Id;
            }
            else assignmentId = unit.ActivityAssignmentId!.Value;
            links.Add(new RouteUnitLink(routeAssignment.Id, unit.UnitId,
                unit.Kind == RouteUnitKind.Activity ? RouteLinkKind.Activity : RouteLinkKind.Requirement, assignmentId));
        }
        var exclusions = reviewed.ExcludedActivityIds.Distinct().Select(x =>
            new RouteActivityExclusion(routeAssignment.Id, x, request.ActorId, clock.UtcNow)).ToArray();
        await assignmentWriter.StageAsync(new RouteAssignmentWriteSet(routeAssignment, route.Version, previous?.Id,
            newActivities, links, exclusions, planned.Plan.CatalogRevisions), token);
        operation.RecordResult(business.StudentId, RouteAssignmentOperationItemStatus.Applied, "applied", "Ruta asignada.");
        await operations.StageAsync(operation, token);
        return new(new RouteConfirmationResult(operation.Id, "applied"), true);
    }

    private async Task<RouteAuthorizedWork<RouteConfirmationResult>> FinishAsync(RouteAssignmentOperation operation,
        Guid studentId, string code, bool invalidate, CancellationToken token)
    {
        var status = code == "already_assigned" ? RouteAssignmentOperationItemStatus.AlreadyAssigned :
            code is "authorization_unavailable" or "approval_unavailable" or "catalog_unavailable" or "business_unavailable"
                ? RouteAssignmentOperationItemStatus.Failed : RouteAssignmentOperationItemStatus.Skipped;
        operation.RecordResult(studentId, status, code, "No se aplicaron cambios.");
        await operations.StageAsync(operation, token);
        if (invalidate) await previews.InvalidateAsync(operation.PreviewId, operation.ActorId, token);
        return Work(operation.Id, code);
    }

    private static bool IsGlobalConflict(string code) => code is "route_changed" or "empty_route" or
        "duplicate_route_activity" or "route_activity_hidden" or "activity_configuration_invalid" or "catalog_changed";
    private static RouteAuthorizedWork<RouteConfirmationResult> Work(Guid? id, string code) =>
        new(new RouteConfirmationResult(id, code), false);
}
