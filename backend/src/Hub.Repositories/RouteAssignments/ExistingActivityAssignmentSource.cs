using System.Security.Cryptography;
using System.Text.Json;
using Hub.Business.RouteAssignments;
using Hub.Models.RouteAssignments;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hub.Repositories.RouteAssignments;

/// <summary>Lee las asignaciones activas del negocio y la disponibilidad vigente del catálogo.</summary>
/// <remarks>La revisión detecta cambios de contenido; por sí sola no serializa la confirmación.</remarks>
public sealed class ExistingActivityAssignmentSource(HubDbContext db) : IExistingActivityAssignmentSource
{
    public async Task<ExistingAssignmentsSnapshot> FindActiveAsync(Guid studentId, CancellationToken cancellationToken)
    {
        if (studentId == Guid.Empty) throw new ArgumentException("El negocio es obligatorio.", nameof(studentId));
        var rows = await (from assignment in db.ActivityAssignments.AsNoTracking()
                          join activity in db.CatalogActivities.AsNoTracking() on assignment.ActivityId equals activity.Id
                          where assignment.StudentId == studentId && assignment.Status == (int)ActivityAssignmentStatus.Active
                          orderby assignment.Id
                          select new
                          {
                              assignment.Id, assignment.StudentId, assignment.ActivityId, assignment.TypeId,
                              assignment.AssignedAtUtc, activity.AvailableForSelection, CatalogTypeId = activity.TypeId
                          }).ToListAsync(cancellationToken);
        if (rows.Any(x => x.TypeId != x.CatalogTypeId))
            throw new InvalidOperationException("La asignación no coincide con el tipo del catálogo.");
        var candidates = rows.Select(x => new ExistingActivityCandidate(x.Id, x.StudentId, x.ActivityId, x.TypeId,
            x.AssignedAtUtc, true, x.AvailableForSelection, null)).ToArray();
        var revisionBytes = JsonSerializer.SerializeToUtf8Bytes(new { StudentId = studentId, Rows = rows });
        var revision = Convert.ToBase64String(SHA256.HashData(revisionBytes));
        return new ExistingAssignmentsSnapshot(studentId, Array.AsReadOnly(candidates), revision);
    }
}
