using Hub.Business.Authorization;
using Hub.Business.RouteAssignments;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hub.Repositories.RouteAssignments;

/// <summary>Resuelve la identidad local solo después de comprobar el permiso general de lectura.</summary>
public sealed class SqlActivityRetirementAssignmentLookup(HubDbContext db, BusinessAuthorizationService authorization)
    : IActivityRetirementAssignmentLookup
{
    public async Task<Guid?> FindStudentIdAsync(Guid actorId, Guid assignmentId, CancellationToken cancellationToken)
    {
        var decision = await authorization.AuthorizeAsync(new(actorId, ProtectedBusinessAction.Read, null,
            BusinessLifecycleState.Unknown, null, null, "ActivityAssignment"), cancellationToken);
        if (!decision.Allowed) return null;
        return await db.ActivityAssignments.AsNoTracking().Where(x => x.Id == assignmentId)
            .Select(x => (Guid?)x.StudentId).SingleOrDefaultAsync(cancellationToken);
    }
}
