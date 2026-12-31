using System.Data;
using Hub.Business.Authorization;
using Hub.Business.DirectActivityAssignments;
using Hub.Business.Identity;
using Hub.Business.RouteAssignments;
using Hub.Models.Enums;
using Hub.Models.Identity;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hub.Repositories.RouteAssignments;

/// <summary>Lee asignaciones activas e históricas de la fuente compartida, con autorización local.</summary>
public sealed class SqlStudentActivityAssignmentsQuery(HubDbContext db, IEnumerable<IAssignmentBusinessContextSource> sources,
    BusinessAuthorizationService authorization, ITransactionalSecurityEventWriter audit, IClock clock) : IStudentActivityAssignmentsQuery
{
    public async Task<StudentActivityAssignmentsResult> FindAsync(Guid actorId, Guid studentId, CancellationToken cancellationToken)
    {
        if (actorId == Guid.Empty || studentId == Guid.Empty) return new("invalid_input");
        var providers = sources.ToArray();
        if (providers.Length != 1) return new("authorization_unavailable");
        AssignmentBusinessContext? business;
        try { business = await providers[0].FindCurrentAsync(actorId, studentId, cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception) { return new("authorization_unavailable"); }
        if (business is null || business.StudentId != studentId || business.OwnerAccountId == Guid.Empty ||
            string.IsNullOrWhiteSpace(business.Revision)) return new("authorization_unavailable");
        if (!db.Database.IsSqlServer() || db.Database.CurrentTransaction is not null || db.ChangeTracker.HasChanges())
            throw new InvalidOperationException("La consulta requiere un contexto SQL limpio.");
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var actorExists = await SqlRouteAuthorizationLocks.AcquireAsync(db, actorId, [business], cancellationToken);
        business = (await SqlRouteAuthorizationLocks.RevalidateOwnersAsync(db, [business], cancellationToken))[0];
        var read = await authorization.EvaluateReadForTransactionAsync(new(actorId, ProtectedBusinessAction.Read,
            studentId, business.State, business.OwnerAccountId, null, "Student"), cancellationToken);
        if (!read.Allowed)
        {
            audit.Stage(new SecurityEvent(actorExists ? actorId : null, SecurityEventAction.BusinessReadDenied,
                SecurityEventOutcome.Denied, clock.UtcNow.ToUniversalTime())
            { TargetType = "Student", TargetId = studentId.ToString("D"), AuthorizationBasis = read.AuthorizationBasis, Reason = read.ReasonCode.ToString() });
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new("permission_denied");
        }
        var mutation = await authorization.EvaluateForTransactionAsync(new(actorId, ProtectedBusinessAction.Mutate,
            studentId, business.State, business.OwnerAccountId, null, "Student"), cancellationToken);
        var currentRoute = await db.RouteAssignments.AsNoTracking().SingleOrDefaultAsync(
            x => x.StudentId == studentId && x.Status == 0, cancellationToken);
        var assignments = await (from assignment in db.ActivityAssignments.AsNoTracking()
                                 join activity in db.CatalogActivities.AsNoTracking() on assignment.ActivityId equals activity.Id
                                 join type in db.ActivityTypes.AsNoTracking() on assignment.TypeId equals type.Id
                                 where assignment.StudentId == studentId
                                 orderby assignment.AssignedAtUtc descending
                                 select new { assignment.Id, assignment.ActivityId, activity.Name, TypeName = type.Name, assignment.Status, assignment.AssignedAtUtc, assignment.AssignedByUserId }).ToArrayAsync(cancellationToken);
        var routeHistory = await (from route in db.RouteAssignments.AsNoTracking()
                                  join version in db.RouteVersions.AsNoTracking() on route.RouteVersionId equals version.Id
                                  where route.StudentId == studentId
                                  orderby route.CreatedAtUtc descending
                                  select new { route.Id, version.Name, route.CreatedAtUtc, route.CreatedByUserId })
            .ToArrayAsync(cancellationToken);
        var links = await (from link in db.RouteUnitLinks.AsNoTracking()
                           join route in db.RouteAssignments.AsNoTracking() on link.RouteAssignmentId equals route.Id
                           where route.StudentId == studentId && route.Status == 0
                           select new { link.ActivityAssignmentId, link.ConcreteUnitId, link.RequirementUnitId }).ToArrayAsync(cancellationToken);
        var retirements = await (from retirement in db.ActivityRetirementRecords.AsNoTracking()
                                 join securityEvent in db.SecurityEvents.AsNoTracking() on retirement.SecurityEventId equals securityEvent.Id
                                 where retirement.StudentId == studentId
                                 select new { retirement.AssignmentId, retirement.Reason, securityEvent.OccurredAtUtc,
                                     retirement.RouteAssignmentId, retirement.RouteVersionId, retirement.ConcreteUnitId, retirement.RequirementUnitId,
                                     securityEvent.ActorAccountId })
            .ToDictionaryAsync(x => x.AssignmentId, cancellationToken);
        var accountIds = assignments.Select(x => x.AssignedByUserId).Concat(routeHistory.Select(x => x.CreatedByUserId))
            .Concat(retirements.Values.Where(x => x.ActorAccountId.HasValue).Select(x => x.ActorAccountId!.Value))
            .Distinct().ToArray();
        var accounts = await db.Accounts.AsNoTracking().Where(x => accountIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Email, cancellationToken);
        var concreteIds = links.Select(x => x.ConcreteUnitId).Concat(retirements.Values.Select(x => x.ConcreteUnitId))
            .Where(x => x.HasValue).Select(x => x!.Value).ToArray();
        var requirementIds = links.Select(x => x.RequirementUnitId).Concat(retirements.Values.Select(x => x.RequirementUnitId))
            .Where(x => x.HasValue).Select(x => x!.Value).ToArray();
        var concrete = await (from unit in db.RouteVersionActivities.AsNoTracking()
                              join activity in db.CatalogActivities.AsNoTracking() on unit.ActivityId equals activity.Id
                              where concreteIds.Contains(unit.Id)
                              select new { unit.Id, activity.Name }).ToDictionaryAsync(x => x.Id, x => x.Name, cancellationToken);
        var requirements = await (from unit in db.RouteVersionRequirements.AsNoTracking()
                                  join type in db.ActivityTypes.AsNoTracking() on unit.ActivityTypeId equals type.Id
                                  where requirementIds.Contains(unit.Id)
                                  select new { unit.Id, type.Name }).ToDictionaryAsync(x => x.Id, x => x.Name, cancellationToken);
        var views = assignments.Select(x =>
        {
            var link = links.SingleOrDefault(y => y.ActivityAssignmentId == x.Id);
            var unitName = link?.ConcreteUnitId is Guid concreteId ? concrete.GetValueOrDefault(concreteId)
                : link?.RequirementUnitId is Guid requirementId ? requirements.GetValueOrDefault(requirementId) : null;
            var retired = retirements.GetValueOrDefault(x.Id);
            var previousName = retired?.ConcreteUnitId is Guid previousConcrete ? concrete.GetValueOrDefault(previousConcrete)
                : retired?.RequirementUnitId is Guid previousRequirement ? requirements.GetValueOrDefault(previousRequirement) : null;
            return new StudentActivityAssignmentView(x.Id, x.Name, x.Status == 0, x.Status == 0 && mutation.Allowed,
                unitName, retired?.OccurredAtUtc, retired?.Reason, retired?.RouteAssignmentId, retired?.RouteVersionId,
                retired?.ConcreteUnitId ?? retired?.RequirementUnitId,
                retired?.ConcreteUnitId is not null ? "activity" : retired?.RequirementUnitId is not null ? "requirement" : null, previousName,
                x.AssignedAtUtc, accounts.GetValueOrDefault(x.AssignedByUserId),
                retired?.ActorAccountId is Guid retiredActor ? accounts.GetValueOrDefault(retiredActor) : null, x.TypeName,
                x.ActivityId, DirectAssignmentRelations.Classify(x.Status == 0, currentRoute is not null, link is not null));
        }).ToArray();
        var routeViews = routeHistory.Select(x => new StudentRouteAssignmentHistoryView(x.Id, x.Name, x.CreatedAtUtc,
            accounts.GetValueOrDefault(x.CreatedByUserId))).ToArray();
        await transaction.CommitAsync(cancellationToken);
        return new("ok", views, routeViews, currentRoute is null ? null :
            new StudentRouteRevisionView(currentRoute.Id, Convert.ToBase64String(currentRoute.Version)), mutation.Allowed);
    }
}
