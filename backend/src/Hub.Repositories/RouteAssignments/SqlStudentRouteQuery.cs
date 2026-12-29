using System.Data;
using Hub.Business.Authorization;
using Hub.Business.Identity;
using Hub.Business.RouteAssignments;
using Hub.Models.Enums;
using Hub.Models.Identity;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hub.Repositories.RouteAssignments;

/// <summary>Proyecta la malla vigente sin exponer identidades internas del catálogo.</summary>
public sealed class SqlStudentRouteQuery(HubDbContext db, IEnumerable<IAssignmentBusinessContextSource> sources,
    BusinessAuthorizationService authorization, ITransactionalSecurityEventWriter audit, IClock clock) : IStudentRouteQuery
{
    public async Task<StudentRouteQueryResult> FindAsync(Guid actorId, Guid studentId, CancellationToken token)
    {
        if (actorId == Guid.Empty || studentId == Guid.Empty) return new("invalid_input");
        var providers = sources.ToArray();
        if (providers.Length == 0) return new("assignment_source_not_configured");
        if (providers.Length != 1) return new("authorization_unavailable");
        AssignmentBusinessContext? business;
        try { business = await providers[0].FindCurrentAsync(actorId, studentId, token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { return new("authorization_unavailable"); }
        if (business is null || business.StudentId != studentId || business.OwnerAccountId == Guid.Empty ||
            string.IsNullOrWhiteSpace(business.Revision)) return new("authorization_unavailable");
        if (!db.Database.IsSqlServer() || db.Database.CurrentTransaction is not null || db.ChangeTracker.HasChanges())
            throw new InvalidOperationException("La consulta requiere un contexto SQL limpio.");
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);
        var actorExists = await SqlRouteAuthorizationLocks.AcquireAsync(db, actorId, [business], token);
        var originalOwner = business.OwnerAccountId;
        business = (await SqlRouteAuthorizationLocks.RevalidateOwnersAsync(db, [business], token))[0];
        var read = await authorization.EvaluateReadForTransactionAsync(new(actorId, ProtectedBusinessAction.Read,
            studentId, business.State, business.OwnerAccountId, null, "Student"), token);
        if (!read.Allowed)
        {
            audit.Stage(new SecurityEvent(actorExists ? actorId : null, SecurityEventAction.BusinessReadDenied,
                SecurityEventOutcome.Denied, clock.UtcNow.ToUniversalTime())
            { TargetType = "Student", TargetId = studentId.ToString("D"), AuthorizationBasis = read.AuthorizationBasis, Reason = read.ReasonCode.ToString() });
            await db.SaveChangesAsync(token); await transaction.CommitAsync(token);
            return new("permission_denied");
        }
        var mutation = await authorization.EvaluateForTransactionAsync(new(actorId, ProtectedBusinessAction.Mutate,
            studentId, business.State, business.OwnerAccountId, null, "Student"), token);
        var canEdit = mutation.Allowed && originalOwner == business.OwnerAccountId;
        var route = await db.RouteAssignments.AsNoTracking().SingleOrDefaultAsync(x => x.StudentId == studentId && x.Status == 0, token);
        if (route is null) { await transaction.CommitAsync(token); return new("ok"); }
        var version = await db.RouteVersions.AsNoTracking().SingleAsync(x => x.Id == route.RouteVersionId, token);
        var activities = await (from unit in db.RouteVersionActivities.AsNoTracking()
                                join activity in db.CatalogActivities.AsNoTracking() on unit.ActivityId equals activity.Id
                                where unit.RouteVersionId == version.Id orderby unit.Position
                                select new { unit.Id, activity.Name, ActivityId = activity.Id }).ToArrayAsync(token);
        var requirements = await (from unit in db.RouteVersionRequirements.AsNoTracking()
                                  join type in db.ActivityTypes.AsNoTracking() on unit.ActivityTypeId equals type.Id
                                  where unit.RouteVersionId == version.Id orderby unit.Position
                                  select new { unit.Id, type.Name }).ToArrayAsync(token);
        var linked = await (from link in db.RouteUnitLinks.AsNoTracking()
                            join activity in db.CatalogActivities.AsNoTracking() on link.ActivityId equals activity.Id
                            where link.RouteAssignmentId == route.Id
                            select new { UnitId = link.ConcreteUnitId ?? link.RequirementUnitId!.Value, activity.Name, link.ActivityAssignmentId }).ToArrayAsync(token);
        var excludedIds = await db.RouteActivityExclusions.AsNoTracking().Where(x => x.RouteAssignmentId == route.Id)
            .Select(x => x.ActivityId).ToArrayAsync(token);
        var current = await db.RouteAssignments.AsNoTracking().SingleOrDefaultAsync(x => x.StudentId == studentId && x.Status == 0, token);
        if (current is null || current.Id != route.Id || !current.Version.SequenceEqual(route.Version)) return new("route_changed");
        var linksByUnit = linked.ToDictionary(x => x.UnitId);
        var units = activities.Select(x => new StudentRouteUnitView(x.Id, x.Name, linksByUnit.GetValueOrDefault(x.Id)?.Name,
                false, linksByUnit.GetValueOrDefault(x.Id)?.ActivityAssignmentId, excludedIds.Contains(x.ActivityId)))
            .Concat(requirements.Select(x => new StudentRouteUnitView(x.Id, x.Name, linksByUnit.GetValueOrDefault(x.Id)?.Name,
                true, linksByUnit.GetValueOrDefault(x.Id)?.ActivityAssignmentId))).ToArray();
        await transaction.CommitAsync(token);
        return new("ok", new StudentRouteView(route.Id, route.RouteVersionId, Convert.ToBase64String(route.Version), version.Name, version.VersionNumber, canEdit, units));
    }
}
