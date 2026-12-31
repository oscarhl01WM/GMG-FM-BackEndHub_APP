using System.Data;
using Hub.Business.ActivityResults;
using Hub.Business.ActivityTracking;
using Hub.Business.Authorization;
using Hub.Business.Identity;
using Hub.Business.RouteAssignments;
using Hub.Models.Enums;
using Hub.Models.Identity;
using Hub.Repositories.Persistence;
using Hub.Repositories.RouteAssignments;
using Hub.Repositories.ActivityTracking;
using Microsoft.EntityFrameworkCore;

namespace Hub.Repositories.ActivityResults;

/// <summary>Lista asignaciones individuales autorizadas de ruta y directas para un negocio.</summary>
public sealed class StudentActivityAssignmentQuery(HubDbContext db, IEnumerable<IAssignmentBusinessContextSource> sources,
    BusinessAuthorizationService authorization, ITransactionalSecurityEventWriter audit, IClock clock, IActivityResultSessionValidator sessions,
    SqlActivityTrackingResultsSource trackingResults) : IStudentActivityAssignmentQuery
{
    public async Task<StudentActivityAssignmentQueryResult> FindAsync(Guid actorId, Guid studentId, int offset, int limit, CancellationToken token)
    {
        if (actorId == Guid.Empty || studentId == Guid.Empty || !ActivityResultPaging.IsValid(offset, limit)) return new("invalid_input");
        var providers = sources.ToArray();
        if (providers.Length != 1) return new("authorization_unavailable");
        var business = await providers[0].FindCurrentAsync(actorId, studentId, token);
        if (business is null || business.StudentId != studentId || business.OwnerAccountId == Guid.Empty ||
            business.State == BusinessLifecycleState.Unknown || string.IsNullOrWhiteSpace(business.Revision)) return new("authorization_unavailable");
        if (!db.Database.IsSqlServer() || db.Database.CurrentTransaction is not null || db.ChangeTracker.HasChanges())
            throw new InvalidOperationException("La consulta requiere un contexto SQL limpio.");
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);
        var actorExists = await SqlRouteAuthorizationLocks.AcquireAsync(db, actorId, [business], token);
        if (!await sessions.IsValidAsync(actorId, token)) return new("session_invalid");
        var originalOwner = business.OwnerAccountId;
        business = (await SqlRouteAuthorizationLocks.RevalidateOwnersAsync(db, [business], token))[0];
        var read = await authorization.EvaluateReadForTransactionAsync(new(actorId, ProtectedBusinessAction.Read,
            studentId, business.State, business.OwnerAccountId, null, "Student"), token);
        if (!read.Allowed)
        {
            audit.Stage(new SecurityEvent(actorExists ? actorId : null, SecurityEventAction.BusinessReadDenied,
                SecurityEventOutcome.Denied, clock.UtcNow.ToUniversalTime())
            { TargetType = "Student", TargetId = studentId.ToString("D"), AuthorizationBasis = read.AuthorizationBasis, Reason = read.ReasonCode.ToString() });
            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            return new("permission_denied");
        }
        var mutation = await authorization.EvaluateForTransactionAsync(new(actorId, ProtectedBusinessAction.Mutate,
            studentId, business.State, business.OwnerAccountId, null, "Student"), token);
        var canEdit = mutation.Allowed && originalOwner == business.OwnerAccountId;
        var records = await (from assignment in db.ActivityAssignments.AsNoTracking()
            join activity in db.CatalogActivities.AsNoTracking() on assignment.ActivityId equals activity.Id
            join type in db.ActivityTypes.AsNoTracking() on assignment.TypeId equals type.Id
            join result in db.ActivityResults.AsNoTracking() on assignment.Id equals result.AssignmentId into results
            from result in results.DefaultIfEmpty()
            where assignment.StudentId == studentId
            orderby assignment.Id
            select new { assignment.Id, assignment.StudentId, assignment.ActivityId, activity.Name, TypeName = type.Name,
                assignment.Status, Linked = db.RouteUnitLinks.Any(link => link.ActivityAssignmentId == assignment.Id),
                CriterionState = result == null ? null : result.CriterionState, IsComplete = result != null && result.IsComplete })
            .Skip(offset).Take(limit + 1).ToArrayAsync(token);
        var slice = ActivityResultPaging.Create(records, offset, limit);
        var tracking = await trackingResults.ReadWithinTransactionAsync(slice.Items.Select(row => row.Id).ToArray(), [], token);
        var items = slice.Items.Select(row => StudentActivityAssignmentProjection.Create(studentId,
            new(row.Id, row.StudentId, row.ActivityId, row.Name, row.TypeName, row.Linked, row.Status == 0, row.CriterionState, row.IsComplete), canEdit)
            with { ActivityState = ActivityTrackingProjection.Evaluation(row.Id, tracking).ActivityState.Value }).ToArray();
        if (!await sessions.IsValidAsync(actorId, token)) return new("session_invalid");
        await transaction.CommitAsync(token);
        return new("ok", new(items, slice.Offset, slice.Limit, slice.HasMore));
    }
}
