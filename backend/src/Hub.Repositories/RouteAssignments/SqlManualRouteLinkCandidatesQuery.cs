using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using Hub.Business.Authorization;
using Hub.Business.Activities;
using Hub.Business.ActivityTypes;
using Hub.Business.Identity;
using Hub.Business.RouteAssignments;
using Hub.Models.Enums;
using Hub.Models.Identity;
using Hub.Models.Activities;
using Hub.Models.RouteAssignments;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hub.Repositories.RouteAssignments;

/// <summary>Lee candidatas bajo autorización y revalida el conjunto completo antes de paginar.</summary>
public sealed class SqlManualRouteLinkCandidatesQuery(
    HubDbContext db, IEnumerable<IAssignmentBusinessContextSource> businessSources,
    BusinessAuthorizationService authorization, ITransactionalSecurityEventWriter audit,
    ManualRouteLinkCandidatePolicy policy, IClock clock) : IManualRouteLinkCandidatesQuery
{
    public async Task<ManualCandidateQueryResult> FindAsync(ManualCandidateQuery request, CancellationToken token)
    {
        if (request is null || request.ActorId == Guid.Empty || request.RouteAssignmentId == Guid.Empty ||
            request.UnitId == Guid.Empty || request.Page < 1 || request.PageSize < 1 ||
            (request.Page > 1 && !request.CandidateSetToken.HasValue) || request.CandidateSetToken == Guid.Empty)
            return new("invalid_input");
        var sources = businessSources.ToArray();
        if (sources.Length != 1) return new("authorization_unavailable");
        var identity = await db.RouteAssignments.AsNoTracking().Where(x => x.Id == request.RouteAssignmentId)
            .Select(x => new { x.StudentId, x.RouteVersionId }).SingleOrDefaultAsync(token);
        if (identity is null) return new("not_found");
        AssignmentBusinessContext? business;
        try { business = await sources[0].FindCurrentAsync(request.ActorId, identity.StudentId, token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { return new("authorization_unavailable"); }
        if (business is null || business.StudentId != identity.StudentId || business.OwnerAccountId == Guid.Empty ||
            string.IsNullOrWhiteSpace(business.Revision)) return new("authorization_unavailable");
        if (!db.Database.IsSqlServer() || db.Database.CurrentTransaction is not null || db.ChangeTracker.HasChanges())
            throw new InvalidOperationException("La consulta requiere un contexto SQL limpio.");

        // Solo se anticipan identidades; la composición y el catálogo se releen después de bloquear los tipos.
        var candidateTypes = await db.ActivityAssignments.AsNoTracking().Where(x => x.StudentId == identity.StudentId && x.Status == 0)
            .Select(x => x.TypeId).Distinct().ToArrayAsync(token);
        var concreteTypes = await (from unit in db.RouteVersionActivities.AsNoTracking()
                                   join activity in db.CatalogActivities.AsNoTracking() on unit.ActivityId equals activity.Id
                                   where unit.RouteVersionId == identity.RouteVersionId
                                   select activity.TypeId).Distinct().ToArrayAsync(token);
        var requirementTypes = await db.RouteVersionRequirements.AsNoTracking().Where(x => x.RouteVersionId == identity.RouteVersionId)
            .Select(x => x.ActivityTypeId).Distinct().ToArrayAsync(token);
        var typeIds = candidateTypes.Concat(concreteTypes).Concat(requirementTypes).Distinct().OrderBy(x => x).ToArray();

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
        var actorExists = await SqlRouteAuthorizationLocks.AcquireAsync(db, request.ActorId, [business], token);
        var originalOwner = business.OwnerAccountId;
        business = (await SqlRouteAuthorizationLocks.RevalidateOwnersAsync(db, [business], token))[0];
        var context = new BusinessAuthorizationContext(request.ActorId, ProtectedBusinessAction.Mutate,
            business.StudentId, business.State, business.OwnerAccountId, null, "Student");
        var decision = await authorization.EvaluateForTransactionAsync(context, token);
        if (!decision.Allowed)
        {
            audit.Stage(new SecurityEvent(actorExists ? request.ActorId : null, SecurityEventAction.BusinessReadDenied,
                SecurityEventOutcome.Denied, clock.UtcNow.ToUniversalTime())
            { TargetType = "Student", TargetId = business.StudentId.ToString("D"), AuthorizationBasis = decision.AuthorizationBasis, Reason = decision.ReasonCode.ToString() });
            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            return new(decision.ReasonCode == AuthorizationReasonCode.BusinessStateUnavailable ||
                (business.OwnerLookupUnavailable && decision.ReasonCode == AuthorizationReasonCode.OwnerNotResolved)
                ? "authorization_unavailable" : "permission_denied");
        }
        if (originalOwner != business.OwnerAccountId) return new("authorization_unavailable");
        foreach (var typeId in typeIds)
            _ = await db.ActivityTypes.FromSqlInterpolated($"SELECT * FROM [ACTIVITY_TYPE] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {typeId}")
                .AsNoTracking().SingleOrDefaultAsync(token) ?? throw new InvalidOperationException("Tipo no disponible.");
        var student = await db.Students.FromSqlInterpolated($"SELECT * FROM [STUDENT] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {identity.StudentId}")
            .AsNoTracking().SingleOrDefaultAsync(token);
        if (student is null) return new("not_found");
        var route = await db.RouteAssignments.FromSqlInterpolated($"SELECT * FROM [ROUTE_ASSIGNMENT] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {request.RouteAssignmentId}")
            .AsNoTracking().SingleOrDefaultAsync(token);
        if (route is null || route.StudentId != identity.StudentId || route.RouteVersionId != identity.RouteVersionId) return new("route_changed");
        if (route.Status != (int)RouteAssignmentStatus.Active) return new("route_not_active");
        var candidateRows = await (from assignment in db.ActivityAssignments.AsNoTracking()
                                   join activity in db.CatalogActivities.AsNoTracking() on assignment.ActivityId equals activity.Id
                                   join type in db.ActivityTypes.AsNoTracking() on assignment.TypeId equals type.Id
                                   where assignment.StudentId == route.StudentId && assignment.Status == 0
                                   orderby assignment.Id
                                   select new { assignment.Id, assignment.StudentId, assignment.ActivityId, assignment.TypeId,
                                       assignment.AssignedAtUtc, activity.Name, TypeName = type.Name, activity.CreatedAt,
                                       activity.AvailableForSelection, CatalogTypeId = activity.TypeId }).ToArrayAsync(token);
        var activities = await (from unit in db.RouteVersionActivities.AsNoTracking()
                                join activity in db.CatalogActivities.AsNoTracking() on unit.ActivityId equals activity.Id
                                where unit.RouteVersionId == route.RouteVersionId
                                orderby unit.Position
                                select new { unit.Id, unit.ActivityId, activity.TypeId, unit.Position }).ToArrayAsync(token);
        if (candidateRows.Any(x => !typeIds.Contains(x.TypeId) || x.CatalogTypeId != x.TypeId) ||
            activities.Any(x => !typeIds.Contains(x.TypeId))) return new("candidate_set_changed");
        var requirements = await db.RouteVersionRequirements.AsNoTracking().Where(x => x.RouteVersionId == route.RouteVersionId)
            .OrderBy(x => x.Position).ToArrayAsync(token);
        if (requirements.Any(x => !typeIds.Contains(x.ActivityTypeId))) return new("candidate_set_changed");
        var version = await db.RouteVersions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == route.RouteVersionId, token);
        if (version is null) return new("route_changed");
        var links = await db.RouteUnitLinks.AsNoTracking().Where(x => x.RouteAssignmentId == route.Id).ToArrayAsync(token);
        var exclusions = await db.RouteActivityExclusions.AsNoTracking().Where(x => x.RouteAssignmentId == route.Id).ToArrayAsync(token);
        var routeModel = new RouteAssignment(route.Id, route.StudentId, route.RouteVersionId, route.CreatedByUserId, route.CreatedAtUtc, route.Version);
        var routeSnapshot = new RouteVersionSnapshot(version.RouteId, version.Id, version.VersionNumber, version.Name,
            version.IsActive, Convert.ToBase64String(version.Version),
            activities.Select(x => new ConcreteRouteUnit(x.Id, x.ActivityId, x.TypeId, x.Position, true, true, version.Id)).ToArray(),
            requirements.Select(x => new RouteRequirementUnit(x.Id, x.ActivityTypeId, x.Position, version.Id)).ToArray());
        var state = new RouteLinkingState(routeModel, routeSnapshot,
            links.Select(x => new RouteUnitLink(route.Id, x.ConcreteUnitId ?? x.RequirementUnitId!.Value,
                x.ConcreteUnitId.HasValue ? RouteLinkKind.Activity : RouteLinkKind.Requirement, x.ActivityAssignmentId)).ToArray(),
            exclusions.Select(x => new RouteActivityExclusion(route.Id, x.ActivityId, x.ActorId, x.CreatedAtUtc)).ToArray());
        var candidates = candidateRows.Select(x => new ManualRouteCandidateInput(new ExistingActivityCandidate(x.Id,
            x.StudentId, x.ActivityId, x.TypeId, x.AssignedAtUtc, true, x.AvailableForSelection, null),
            x.Name, x.TypeName, x.CreatedAt)).ToArray();
        IReadOnlyList<ManualRouteCandidateView> items;
        IReadOnlyList<ManualNewCandidateView> newItems;
        try
        {
            items = policy.Find(request.ActorId, true, state, request.UnitId, candidates);
            var target = requirements.SingleOrDefault(x => x.Id == request.UnitId);
            var catalog = target is null ? [] : await (from activity in db.CatalogActivities.AsNoTracking()
                join type in db.ActivityTypes.AsNoTracking() on activity.TypeId equals type.Id
                where activity.TypeId == target.ActivityTypeId
                select new { Activity = activity, TypeName = type.Name }).ToArrayAsync(token);
            var priorIds = target is null ? [] : await db.ActivityAssignments.AsNoTracking().Where(x => x.StudentId == route.StudentId && x.Status == 0)
                .Select(x => x.ActivityId).Distinct().ToArrayAsync(token);
            var newCandidates = catalog.Select(row => new ManualNewCandidateInput(row.Activity.Id, row.Activity.TypeId,
                row.Activity.Name, row.TypeName, row.Activity.CreatedAt, Convert.ToBase64String(row.Activity.Version),
                row.Activity.AvailableForSelection, HasValidConfiguration(row.Activity))).ToArray();
            newItems = policy.FindNew(request.ActorId, true, state, request.UnitId, newCandidates, priorIds);
        }
        catch (ManualRouteCandidateException error) { return new(error.Code); }
        var routeRevision = Convert.ToBase64String(route.Version);
        var content = JsonSerializer.SerializeToUtf8Bytes(new { request.ActorId, request.RouteAssignmentId, request.UnitId,
            RouteRevision = routeRevision, Items = items, NewActivities = newItems });
        var digest = SHA256.HashData(content);
        var candidateRevision = Convert.ToBase64String(digest);
        var candidateToken = new Guid(digest.AsSpan(0, 16));
        if (request.CandidateSetToken.HasValue && request.CandidateSetToken != candidateToken) return new("candidate_set_changed");
        var snapshot = new ManualCandidateSnapshot(candidateToken, request.ActorId, route.Id, request.UnitId,
            routeRevision, candidateRevision, items, newItems);
        var finalDecision = await authorization.EvaluateForTransactionAsync(context, token);
        if (!finalDecision.Allowed || finalDecision.AuthorizationBasis != decision.AuthorizationBasis || finalDecision.CoverageId != decision.CoverageId)
            return new("authorization_unavailable");
        var page = snapshot.GetPage(request.ActorId, true, candidateToken, route.Id, request.UnitId,
            routeRevision, candidateRevision, request.Page, request.PageSize);
        await transaction.CommitAsync(token);
        return new("ok", page);
    }

    private static bool HasValidConfiguration(CatalogActivity activity)
    {
        try
        {
            var criteria = ActivityTypeQueryService.ReadCriteria(activity.Criteria);
            return criteria.Count == 1 && ActivityTemplateRules.IsValid(ActivityTemplateRules.Read(activity.ActivityTemplate), criteria[0], activity.SpecialProperties);
        }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException) { return false; }
    }
}
