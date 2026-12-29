using Hub.Business.Identity;
using Hub.Business.Activities;
using Hub.Business.RouteAssignments;
using Hub.Models.RouteAssignments;
using Hub.Models.Enums;
using Hub.Models.Identity;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hub.Repositories.RouteAssignments;

/// <summary>Prepara vínculos y exclusiones sin modificar asignaciones de actividad ni resultados.</summary>
public sealed class ManualRouteLinkRepository(HubDbContext db, IClock clock, ITransactionalSecurityEventWriter audit,
    IActivityCatalogRepository catalog, ActivityAssignmentSnapshotFactory snapshots) : IManualRouteLinkRepository
{
    public Task<Guid?> FindStudentIdAsync(Guid routeAssignmentId, CancellationToken cancellationToken) =>
        db.RouteAssignments.AsNoTracking().Where(x => x.Id == routeAssignmentId)
            .Select(x => (Guid?)x.StudentId).SingleOrDefaultAsync(cancellationToken);

    public async Task StageAsync(ManualRouteLinkRequest request, Guid studentId, CancellationToken cancellationToken)
    {
        if (!db.Database.IsSqlServer() || db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Se requiere una transacción SQL Server autorizada.");
        byte[] expected;
        try { expected = Convert.FromBase64String(request.ExpectedVersion); }
        catch (FormatException) { throw new RouteLinkingException("invalid_input"); }
        if (expected.Length != 8) throw new RouteLinkingException("invalid_input");

        Guid? protectedRouteVersion = null;
        Guid? protectedType = null;
        if (request.NewActivityId is Guid newId)
        {
            // Identificación preliminar únicamente; los valores se comprueban después de adquirir los bloqueos.
            var preliminaryRoute = await db.RouteAssignments.FromSqlInterpolated(
                $"SELECT * FROM [ROUTE_ASSIGNMENT] WITH (READUNCOMMITTED) WHERE [Id] = {request.RouteAssignmentId}")
                .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
            var preliminaryActivity = await db.CatalogActivities.FromSqlInterpolated(
                $"SELECT * FROM [CATALOG_ACTIVITY] WITH (READUNCOMMITTED) WHERE [Id] = {newId}")
                .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
            if (preliminaryRoute is null || preliminaryRoute.StudentId != studentId || preliminaryActivity is null)
                throw new RouteLinkingException("activity_unavailable");
            protectedRouteVersion = preliminaryRoute.RouteVersionId;
            protectedType = preliminaryActivity.TypeId;
            var type = await db.ActivityTypes.FromSqlInterpolated(
                $"SELECT * FROM [ACTIVITY_TYPE] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {protectedType}")
                .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
            var version = await db.RouteVersions.FromSqlInterpolated(
                $"SELECT * FROM [ROUTE_VERSION] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {protectedRouteVersion}")
                .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
            var activity = await db.CatalogActivities.FromSqlInterpolated(
                $"SELECT * FROM [CATALOG_ACTIVITY] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {newId}")
                .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
            if (type is null || version is null || activity is null || activity.TypeId != protectedType)
                throw new RouteLinkingException("activity_unavailable");
        }

        // Todas las operaciones de asignación deben serializar primero el negocio.
        var student = await db.Students.FromSqlInterpolated(
            $"SELECT * FROM [STUDENT] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {studentId}")
            .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (student is null) throw new RouteLinkingException("not_found");
        var route = await db.RouteAssignments.FromSqlInterpolated(
            $"SELECT * FROM [ROUTE_ASSIGNMENT] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {request.RouteAssignmentId}")
            .SingleOrDefaultAsync(cancellationToken);
        if (route is null || route.StudentId != studentId) throw new RouteLinkingException("not_found");
        if (protectedRouteVersion.HasValue && route.RouteVersionId != protectedRouteVersion) throw new RouteLinkingException("route_changed");
        if (route.Status != (int)RouteAssignmentStatus.Active) throw new RouteLinkingException("route_not_active");
        if (!route.Version.SequenceEqual(expected)) throw new RouteLinkingException("route_changed");

        var concrete = await db.RouteVersionActivities.AsNoTracking().SingleOrDefaultAsync(
            x => x.RouteVersionId == route.RouteVersionId && x.Id == request.UnitId, cancellationToken);
        var requirement = await db.RouteVersionRequirements.AsNoTracking().SingleOrDefaultAsync(
            x => x.RouteVersionId == route.RouteVersionId && x.Id == request.UnitId, cancellationToken);
        if (concrete is null && requirement is null) throw new RouteLinkingException("unit_not_found");
        if (concrete is not null && requirement is not null) throw new RouteLinkingException("invalid_route_unit");
        var current = await db.RouteUnitLinks.SingleOrDefaultAsync(x => x.RouteAssignmentId == route.Id &&
            (x.ConcreteUnitId == request.UnitId || x.RequirementUnitId == request.UnitId), cancellationToken);

        Guid changedAssignmentId;
        if (request.ActivityAssignmentId is Guid assignmentId)
        {
            if (current is not null) throw new RouteLinkingException("unit_already_linked");
            var activity = await db.ActivityAssignments.AsNoTracking().SingleOrDefaultAsync(x =>
                x.Id == assignmentId && x.StudentId == studentId && x.Status == (int)ActivityAssignmentStatus.Active,
                cancellationToken);
            if (activity is null) throw new RouteLinkingException("activity_unavailable");
            changedAssignmentId = activity.Id;
            if ((concrete is not null && concrete.ActivityId != activity.ActivityId) ||
                (requirement is not null && requirement.ActivityTypeId != activity.TypeId))
                throw new RouteLinkingException("activity_incompatible");
            if (requirement is not null && await HasPendingConcrete(route, activity.ActivityId, cancellationToken))
                throw new RouteLinkingException("activity_requires_concrete_unit");
            if (await db.RouteUnitLinks.AnyAsync(x => x.RouteAssignmentId == route.Id &&
                x.ActivityAssignmentId == assignmentId, cancellationToken))
                throw new RouteLinkingException("activity_already_linked");
            var exclusion = await db.RouteActivityExclusions.SingleOrDefaultAsync(x =>
                x.RouteAssignmentId == route.Id && x.ActivityId == activity.ActivityId, cancellationToken);
            if (exclusion is not null) db.RouteActivityExclusions.Remove(exclusion);
            db.RouteUnitLinks.Add(new RouteUnitLinkRow
            {
                Id = Guid.NewGuid(), RouteAssignmentId = route.Id, StudentId = studentId,
                RouteVersionId = route.RouteVersionId, ActivityAssignmentId = activity.Id,
                ActivityId = activity.ActivityId, TypeId = activity.TypeId,
                ConcreteUnitId = concrete?.Id, RequirementUnitId = requirement?.Id
            });
        }
        else if (request.NewActivityId is Guid newActivityId)
        {
            if (current is not null) throw new RouteLinkingException("unit_already_linked");
            if (requirement is null || requirement.ActivityTypeId != protectedType)
                throw new RouteLinkingException("activity_incompatible");
            if (await HasPendingConcrete(route, newActivityId, cancellationToken))
                throw new RouteLinkingException("activity_requires_concrete_unit");
            if (await db.ActivityAssignments.AnyAsync(x => x.StudentId == studentId && x.ActivityId == newActivityId &&
                x.Status == (int)ActivityAssignmentStatus.Active, cancellationToken))
                throw new RouteLinkingException("activity_already_assigned");
            var detail = await catalog.FindAsync(newActivityId, cancellationToken);
            if (detail is null) throw new RouteLinkingException("activity_unavailable");
            Hub.Models.RouteAssignments.ActivityAssignment created;
            try { created = snapshots.Create(Guid.NewGuid(), studentId, request.ActorId, detail, request.ExpectedCatalogVersion!, clock.UtcNow); }
            catch (ActivitySnapshotException error) { throw new RouteLinkingException(error.Code); }
            changedAssignmentId = created.Id;
            db.ActivityAssignments.Add(new ActivityAssignmentRow
            {
                Id = created.Id, StudentId = studentId, ActivityId = newActivityId, TypeId = detail.TypeId,
                Status = (int)created.Status, AssignedByUserId = created.AssignedByUserId,
                AssignedAtUtc = created.AssignedAtUtc, CriterionSnapshot = created.CriterionSnapshot, TemplateSnapshot = created.TemplateSnapshot
            });
            var exclusion = await db.RouteActivityExclusions.SingleOrDefaultAsync(x => x.RouteAssignmentId == route.Id && x.ActivityId == newActivityId, cancellationToken);
            if (exclusion is not null) db.RouteActivityExclusions.Remove(exclusion);
            db.RouteUnitLinks.Add(new RouteUnitLinkRow
            {
                Id = Guid.NewGuid(), RouteAssignmentId = route.Id, StudentId = studentId,
                RouteVersionId = route.RouteVersionId, ActivityAssignmentId = created.Id,
                ActivityId = newActivityId, TypeId = detail.TypeId, RequirementUnitId = requirement.Id
            });
        }
        else
        {
            if (current is null) throw new RouteLinkingException("link_changed");
            changedAssignmentId = current.ActivityAssignmentId;
            var active = await db.ActivityAssignments.AsNoTracking().AnyAsync(x =>
                x.Id == current.ActivityAssignmentId && x.StudentId == studentId &&
                x.Status == (int)ActivityAssignmentStatus.Active, cancellationToken);
            if (!active) throw new RouteLinkingException("activity_unavailable");
            db.RouteUnitLinks.Remove(current);
            var exclusion = await db.RouteActivityExclusions.SingleOrDefaultAsync(x =>
                x.RouteAssignmentId == route.Id && x.ActivityId == current.ActivityId, cancellationToken);
            if (exclusion is null) db.RouteActivityExclusions.Add(new RouteActivityExclusionRow
            {
                RouteAssignmentId = route.Id, ActivityId = current.ActivityId,
                ActorId = request.ActorId, CreatedAtUtc = clock.UtcNow.ToUniversalTime()
            });
        }
        // SQL Server no cambia rowversion al insertar o eliminar filas hijas.
        db.Entry(route).Property(x => x.Status).IsModified = true;
        audit.Stage(new SecurityEvent(request.ActorId,
            request.ActivityAssignmentId.HasValue || request.NewActivityId.HasValue ? SecurityEventAction.RouteActivityLinked : SecurityEventAction.RouteActivityUnlinked,
            SecurityEventOutcome.Succeeded, clock.UtcNow.ToUniversalTime())
        {
            TargetType = "RouteAssignment", TargetId = route.Id.ToString("D"),
            Reason = $"Unidad={request.UnitId:D}; asignación de actividad={changedAssignmentId:D}"
        });
    }

    private Task<bool> HasPendingConcrete(RouteAssignmentRow route, Guid activityId, CancellationToken token) =>
        db.RouteVersionActivities.AsNoTracking().AnyAsync(unit => unit.RouteVersionId == route.RouteVersionId && unit.ActivityId == activityId &&
            !db.RouteUnitLinks.Any(link => link.RouteAssignmentId == route.Id && link.ConcreteUnitId == unit.Id), token);
}
