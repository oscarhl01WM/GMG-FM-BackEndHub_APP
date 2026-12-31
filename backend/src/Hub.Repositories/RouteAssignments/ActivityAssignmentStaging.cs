using Hub.Business.RouteAssignments;
using Hub.Repositories.Persistence;

namespace Hub.Repositories.RouteAssignments;

/// <summary>Prepara las mismas filas para rutas y adicionales; el llamador conserva validaciones, auditoría y commit.</summary>
public sealed class ActivityAssignmentStaging(HubDbContext db)
{
    public void Stage(IReadOnlyCollection<NewActivityAssignment> activities, IReadOnlyCollection<RouteUnitLinkRow> links)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("Se requiere una transacción.");
        if (activities.Select(x => x.Assignment.Id).Distinct().Count() != activities.Count ||
            links.Select(x => (x.RouteAssignmentId, x.ActivityAssignmentId)).Distinct().Count() != links.Count ||
            links.Select(x => (x.RouteAssignmentId, x.ConcreteUnitId, x.RequirementUnitId)).Distinct().Count() != links.Count)
            throw new ArgumentException("Las asignaciones y los vínculos deben ser únicos.");
        foreach (var link in links)
        {
            if (link.Id == Guid.Empty || link.StudentId == Guid.Empty || link.RouteAssignmentId == Guid.Empty ||
                link.RouteVersionId == Guid.Empty || (link.ConcreteUnitId.HasValue == link.RequirementUnitId.HasValue))
                throw new ArgumentException("El vínculo debe identificar una única unidad y su pertenencia.");
            var added = activities.SingleOrDefault(x => x.Assignment.Id == link.ActivityAssignmentId);
            if (added is not null && (added.Assignment.StudentId != link.StudentId || added.Assignment.ActivityId != link.ActivityId || added.TypeId != link.TypeId))
                throw new ArgumentException("El vínculo no pertenece a la asignación nueva.");
        }
        db.ActivityAssignments.AddRange(activities.Select(ToRow));
        db.RouteUnitLinks.AddRange(links);
    }

    public static ActivityAssignmentRow ToRow(NewActivityAssignment value) => new()
    {
        Id = value.Assignment.Id, StudentId = value.Assignment.StudentId, ActivityId = value.Assignment.ActivityId,
        TypeId = value.TypeId, Status = (int)value.Assignment.Status, AssignedByUserId = value.Assignment.AssignedByUserId,
        AssignedAtUtc = value.Assignment.AssignedAtUtc, CriterionSnapshot = value.Assignment.CriterionSnapshot,
        TemplateSnapshot = value.Assignment.TemplateSnapshot
    };
}
