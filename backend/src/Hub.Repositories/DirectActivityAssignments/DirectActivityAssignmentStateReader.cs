using System.Data;
using Hub.Business.DirectActivityAssignments;
using Hub.Business.RouteAssignments;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hub.Repositories.DirectActivityAssignments;

internal sealed record DirectPreliminary(string DealId, string ContactId, long Generation,
    Guid? RouteAssignmentId, Guid? RouteVersionId, IReadOnlyDictionary<Guid, Guid> ActivityTypes);

/// <summary>Lee un negocio coherente con las fuentes comunes antes de SQL y sin inferir ausencia de fallas.</summary>
public sealed class DirectActivityAssignmentStateReader(HubDbContext db, IEnumerable<IAssignmentBusinessContextSource> sources,
    DirectActivityAssignmentMutationAuthorizer authorization) : IDirectActivityAssignmentStateReader
{
    internal async Task<AssignmentBusinessContext> FindContextAsync(Guid actorId, Guid studentId, CancellationToken token)
    {
        var providers = sources.ToArray();
        if (providers.Length != 1) throw new DirectAssignmentException("source_unavailable", DirectFailureScope.Shared);
        try
        {
            var business = await providers[0].FindCurrentAsync(actorId, studentId, token);
            if (business is null || business.StudentId != studentId || string.IsNullOrWhiteSpace(business.Revision))
                throw new DirectAssignmentException("source_unavailable", DirectFailureScope.Shared);
            if (business.IsolatedStateDataFailure)
            {
                if (business.State != Hub.Business.Authorization.BusinessLifecycleState.Unknown || business.OwnerLookupUnavailable)
                    throw new DirectAssignmentException("source_unavailable", DirectFailureScope.Shared);
                throw new DirectAssignmentException("business_source_unavailable", DirectFailureScope.Business);
            }
            return business;
        }
        catch (DirectAssignmentException) { throw; }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { throw new DirectAssignmentException("source_unavailable", DirectFailureScope.Shared); }
    }

    internal async Task<DirectPreliminary> PreliminaryAsync(Guid studentId, IReadOnlyList<Guid> activityIds, CancellationToken token)
    {
        var student = await db.Students.AsNoTracking().SingleOrDefaultAsync(x => x.Id == studentId, token);
        if (student is null) throw new DirectAssignmentException("permission_denied");
        var route = await db.RouteAssignments.AsNoTracking().SingleOrDefaultAsync(x => x.StudentId == studentId && x.Status == 0, token);
        var types = await db.CatalogActivities.AsNoTracking().Where(x => activityIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.TypeId, token);
        if (types.Count != activityIds.Count) throw new DirectAssignmentException("activity_hidden", DirectFailureScope.Catalog);
        return new(student.HubspotDealId, student.HubspotContactId, student.AssociationGeneration, route?.Id, route?.RouteVersionId, types);
    }

    public async Task<DirectStateRead> ReadAsync(Guid actorId, Guid studentId, CancellationToken token)
    {
        var preliminary = await PreliminaryAsync(studentId, [], token);
        var business = await FindContextAsync(actorId, studentId, token);
        if (!db.Database.IsSqlServer() || db.Database.CurrentTransaction is not null || db.ChangeTracker.HasChanges())
            throw new InvalidOperationException("La lectura requiere un contexto SQL limpio.");
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
        var allowed = await authorization.EvaluateAsync(actorId, business, token);
        if (!allowed.Decision.Allowed)
        {
            authorization.StageDecision(actorId, allowed);
            await db.SaveChangesAsync(token); await transaction.CommitAsync(token);
            return new(DirectActivityAssignmentMutationAuthorizer.DenialCode(allowed.Decision), null);
        }
        var state = await ReadLockedAsync(allowed.Business, preliminary, token);
        await authorization.RevalidateAsync(actorId, allowed, token);
        await transaction.CommitAsync(token);
        return new(null, state, null, business.OldestAffectedAtUtc is null ? null : new(true, business.OldestAffectedAtUtc));
    }

    internal async Task<DirectAssignmentState> ReadLockedAsync(AssignmentBusinessContext business, DirectPreliminary preliminary, CancellationToken token)
    {
        var id = business.StudentId;
        var student = await db.Students.FromSqlInterpolated($"SELECT * FROM [STUDENT] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {id}")
            .AsNoTracking().SingleOrDefaultAsync(token);
        if (student is null || student.HubspotDealId != preliminary.DealId || student.HubspotContactId != preliminary.ContactId || student.AssociationGeneration != preliminary.Generation)
            throw new DirectAssignmentException("business_changed");
        var route = await db.RouteAssignments.FromSqlInterpolated($"SELECT * FROM [ROUTE_ASSIGNMENT] WITH (UPDLOCK, HOLDLOCK) WHERE [StudentId] = {id} AND [Status] = 0")
            .AsNoTracking().SingleOrDefaultAsync(token);
        if (route?.Id != preliminary.RouteAssignmentId || route?.RouteVersionId != preliminary.RouteVersionId)
            throw new DirectAssignmentException("business_changed");
        var assignments = await db.ActivityAssignments.FromSqlInterpolated($"SELECT * FROM [ACTIVITY_ASSIGNMENT] WITH (UPDLOCK, HOLDLOCK) WHERE [StudentId] = {id} AND [Status] = 0")
            .AsNoTracking().ToArrayAsync(token);
        if (route is null) return new(id, business.Revision, null, [], assignments.Select(x => new DirectExistingAssignment(x.Id, x.ActivityId, x.TypeId, null)).ToArray(), new HashSet<Guid>());
        var version = await db.RouteVersions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == route.RouteVersionId, token);
        if (version is null) throw new DirectAssignmentException("source_unavailable", DirectFailureScope.Shared);
        var concrete = await (from unit in db.RouteVersionActivities.AsNoTracking()
                              join activity in db.CatalogActivities.AsNoTracking() on unit.ActivityId equals activity.Id
                              where unit.RouteVersionId == route.RouteVersionId
                              select new DirectAssignmentUnit(unit.Id, "activity", activity.TypeId, activity.Id, unit.Position, activity.Name)).ToArrayAsync(token);
        var requirements = await (from unit in db.RouteVersionRequirements.AsNoTracking()
                                  join type in db.ActivityTypes.AsNoTracking() on unit.ActivityTypeId equals type.Id
                                  where unit.RouteVersionId == route.RouteVersionId
                                  select new DirectAssignmentUnit(unit.Id, "requirement", type.Id, null, unit.Position, type.Name)).ToArrayAsync(token);
        var links = await db.RouteUnitLinks.FromSqlInterpolated($"SELECT * FROM [ROUTE_UNIT_LINK] WITH (UPDLOCK, HOLDLOCK) WHERE [RouteAssignmentId] = {route.Id}")
            .AsNoTracking().ToArrayAsync(token);
        var exclusions = await db.RouteActivityExclusions.FromSqlInterpolated($"SELECT * FROM [ROUTE_ACTIVITY_EXCLUSION] WITH (UPDLOCK, HOLDLOCK) WHERE [RouteAssignmentId] = {route.Id}")
            .AsNoTracking().Select(x => x.ActivityId).ToArrayAsync(token);
        var units = concrete.Concat(requirements).ToArray();
        foreach (var link in links)
        {
            var assignment = assignments.SingleOrDefault(x => x.Id == link.ActivityAssignmentId);
            var unit = units.SingleOrDefault(x => x.UnitId == (link.ConcreteUnitId ?? link.RequirementUnitId));
            if (assignment is null || unit is null || assignment.ActivityId != link.ActivityId || assignment.TypeId != link.TypeId ||
                link.StudentId != id || link.RouteVersionId != route.RouteVersionId || unit.TypeId != assignment.TypeId ||
                (unit.Kind == "activity" && unit.ActivityId != assignment.ActivityId))
                throw new DirectAssignmentException("source_unavailable", DirectFailureScope.Shared);
        }
        return new(id, business.Revision, new(route.Id, route.RouteVersionId, version.VersionNumber, Convert.ToBase64String(route.Version), version.Name), units,
            assignments.Select(x => new DirectExistingAssignment(x.Id, x.ActivityId, x.TypeId,
                links.SingleOrDefault(l => l.ActivityAssignmentId == x.Id) is { } link ? link.ConcreteUnitId ?? link.RequirementUnitId : null)).ToArray(), exclusions.ToHashSet());
    }
}
