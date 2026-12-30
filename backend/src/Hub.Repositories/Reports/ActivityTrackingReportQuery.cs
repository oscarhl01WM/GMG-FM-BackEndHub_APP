using System.Data;
using Hub.Business.Reports;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hub.Repositories.Reports;

/// <summary>Instantánea de asignaciones y catálogo para negocios ya autorizados y activos.</summary>
public sealed class ActivityTrackingReportQuery(HubDbContext db) : IActivityTrackingReportQuery
{
    public async Task<ActivityTrackingReportSnapshot> ReadAsync(IReadOnlyList<Guid> authorizedActiveBusinessIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(authorizedActiveBusinessIds);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var snapshot = await ReadProjectionAsync(authorizedActiveBusinessIds, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return snapshot;
    }

    // El llamador de producción mantiene una transacción serializable durante todas las lecturas.
    internal async Task<ActivityTrackingReportSnapshot> ReadProjectionAsync(IReadOnlyList<Guid> authorizedActiveBusinessIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(authorizedActiveBusinessIds);
        var ids = authorizedActiveBusinessIds.Distinct().ToArray();
        if (ids.Any(id => id == Guid.Empty)) throw new ArgumentException("La identidad del negocio es obligatoria.", nameof(authorizedActiveBusinessIds));
        var routes = await db.RouteAssignments.AsNoTracking().Where(item => item.Status == 0 && ids.Contains(item.StudentId))
            .ToArrayAsync(cancellationToken);
        if (routes.GroupBy(item => item.StudentId).Any(group => group.Count() > 1))
            throw new InvalidOperationException("Hay rutas vigentes incompatibles.");
        var routeIds = routes.Select(item => item.Id).ToArray();
        var usedVersionIds = routes.Select(item => item.RouteVersionId).Distinct().ToArray();
        var versions = await db.RouteVersions.AsNoTracking().Where(version => version.IsActive || usedVersionIds.Contains(version.Id))
            .Select(version => new ReportRouteVersion(version.Id, version.RouteId, version.VersionNumber, version.Name, version.IsActive))
            .ToArrayAsync(cancellationToken);
        if (usedVersionIds.Except(versions.Select(item => item.VersionId)).Any())
            throw new InvalidOperationException("Una versión de ruta no está disponible.");
        var versionIds = versions.Select(item => item.VersionId).ToArray();
        var activities = await (from unit in db.RouteVersionActivities.AsNoTracking()
            join activity in db.CatalogActivities.AsNoTracking() on unit.ActivityId equals activity.Id
            join type in db.ActivityTypes.AsNoTracking() on activity.TypeId equals type.Id
            where versionIds.Contains(unit.RouteVersionId)
            select new ReportRouteActivity(unit.RouteVersionId, activity.Id, activity.Name, type.Id, type.Name))
            .ToArrayAsync(cancellationToken);
        var assignments = await (from assignment in db.ActivityAssignments.AsNoTracking()
            join activity in db.CatalogActivities.AsNoTracking() on assignment.ActivityId equals activity.Id
            join type in db.ActivityTypes.AsNoTracking() on assignment.TypeId equals type.Id
            where assignment.Status == 0 && ids.Contains(assignment.StudentId)
            select new { assignment.Id, assignment.StudentId, assignment.ActivityId, ActivityName = activity.Name,
                TypeId = type.Id, TypeName = type.Name, assignment.CriterionSnapshot, assignment.TemplateSnapshot })
            .ToArrayAsync(cancellationToken);
        var links = await db.RouteUnitLinks.AsNoTracking().Where(link => routeIds.Contains(link.RouteAssignmentId))
            .ToArrayAsync(cancellationToken);
        var assignmentIds = assignments.Select(item => item.Id).ToArray();
        var results = await db.ActivityResults.AsNoTracking().Where(result => assignmentIds.Contains(result.AssignmentId))
            .Select(result => new { result.AssignmentId, result.Values }).ToArrayAsync(cancellationToken);
        var currentRoutes = routes.ToDictionary(item => item.Id);
        var groupedLinks = links.GroupBy(item => item.ActivityAssignmentId).ToDictionary(group => group.Key, group => group.ToArray());
        var values = results.ToDictionary(item => item.AssignmentId, item => item.Values);
        var projected = new List<ReportAssignmentSnapshot>(assignments.Length);
        foreach (var assignment in assignments)
        {
            Guid? version = null;
            if (groupedLinks.TryGetValue(assignment.Id, out var matches))
            {
                if (matches.Length != 1) throw new InvalidOperationException("Hay vínculos vigentes incompatibles.");
                var link = matches[0];
                var route = currentRoutes[link.RouteAssignmentId];
                if (route.StudentId != assignment.StudentId || link.StudentId != assignment.StudentId ||
                    route.RouteVersionId != link.RouteVersionId || link.ActivityId != assignment.ActivityId || link.TypeId != assignment.TypeId)
                    throw new InvalidOperationException("El vínculo vigente no corresponde a la asignación.");
                version = route.RouteVersionId;
            }
            projected.Add(new(assignment.Id, assignment.StudentId, assignment.ActivityId, assignment.ActivityName,
                assignment.TypeId, assignment.TypeName, version, assignment.CriterionSnapshot, assignment.TemplateSnapshot,
                values.GetValueOrDefault(assignment.Id)));
        }
        return new(versions, activities, projected);
    }
}
