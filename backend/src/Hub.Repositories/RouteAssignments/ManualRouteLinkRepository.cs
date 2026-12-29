using Hub.Business.Identity;
using Hub.Business.RouteAssignments;
using Hub.Models.RouteAssignments;
using Hub.Models.Enums;
using Hub.Models.Identity;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hub.Repositories.RouteAssignments;

/// <summary>Prepara vínculos y exclusiones sin modificar asignaciones de actividad ni resultados.</summary>
public sealed class ManualRouteLinkRepository(HubDbContext db, IClock clock, ITransactionalSecurityEventWriter audit) : IManualRouteLinkRepository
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

        // Todas las operaciones de asignación deben serializar primero el negocio.
        var student = await db.Students.FromSqlInterpolated(
            $"SELECT * FROM [STUDENT] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {studentId}")
            .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (student is null) throw new RouteLinkingException("not_found");
        var route = await db.RouteAssignments.FromSqlInterpolated(
            $"SELECT * FROM [ROUTE_ASSIGNMENT] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {request.RouteAssignmentId}")
            .SingleOrDefaultAsync(cancellationToken);
        if (route is null || route.StudentId != studentId) throw new RouteLinkingException("not_found");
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
            request.ActivityAssignmentId.HasValue ? SecurityEventAction.RouteActivityLinked : SecurityEventAction.RouteActivityUnlinked,
            SecurityEventOutcome.Succeeded, clock.UtcNow.ToUniversalTime())
        {
            TargetType = "RouteAssignment", TargetId = route.Id.ToString("D"),
            Reason = $"Unidad={request.UnitId:D}; asignación de actividad={changedAssignmentId:D}"
        });
    }
}
