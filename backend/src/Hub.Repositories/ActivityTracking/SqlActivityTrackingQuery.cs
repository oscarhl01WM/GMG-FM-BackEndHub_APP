using Hub.Business.ActivityTracking;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hub.Repositories.ActivityTracking;

/// <summary>Consulta en lote las asignaciones del conjunto de negocios previamente autorizado.</summary>
public sealed class SqlActivityTrackingQuery(HubDbContext db) : IActivityTrackingQuery
{
    public async Task<IReadOnlyList<TrackingAssignment>> ReadAsync(IReadOnlyList<Guid> authorizedStudentIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(authorizedStudentIds);
        if (authorizedStudentIds.Count == 0) return [];
        var ids = authorizedStudentIds.Distinct().ToArray();
        var rows = await (from assignment in db.ActivityAssignments.AsNoTracking()
                          join activity in db.CatalogActivities.AsNoTracking() on assignment.ActivityId equals activity.Id
                          join type in db.ActivityTypes.AsNoTracking() on assignment.TypeId equals type.Id
                          join currentRoute in db.RouteAssignments.AsNoTracking().Where(x => x.Status == 0)
                              on assignment.StudentId equals currentRoute.StudentId into routes
                          from route in routes.DefaultIfEmpty()
                          join version in db.RouteVersions.AsNoTracking() on route.RouteVersionId equals version.Id into versions
                          from version in versions.DefaultIfEmpty()
                          where ids.Contains(assignment.StudentId)
                          select new TrackingAssignment(assignment.Id, assignment.StudentId, assignment.Status == 1,
                              type.Name, activity.Name, assignment.CriterionSnapshot, assignment.TemplateSnapshot,
                              version == null ? null : version.Id, version == null ? null : version.Name,
                              version == null ? null : version.VersionNumber, route != null && version == null)).ToArrayAsync(cancellationToken);
        return rows;
    }
}
