using System.Data;
using System.Security.Cryptography;
using System.Text;
using Hub.Business.Authorization;
using Hub.Business.Identity;
using Hub.Business.RouteAssignments;
using Hub.Models.Enums;
using Hub.Models.Identity;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hub.Repositories.RouteAssignments;

/// <summary>Confirma el retiro y su evidencia en la misma transacción SQL que usa RUT-03.</summary>
public sealed class SqlActivityRetirementExecutor(HubDbContext db, BusinessAuthorizationService authorization,
    ITransactionalSecurityEventWriter audit, IClock clock) : IActivityRetirementExecutor
{
    public async Task<ActivityRetirementResult> ExecuteAsync(ActivityRetirementRequest request,
        AssignmentBusinessContext business, CancellationToken cancellationToken)
    {
        if (!db.Database.IsSqlServer() || db.Database.CurrentTransaction is not null || db.ChangeTracker.HasChanges())
            throw new InvalidOperationException("El retiro requiere un contexto SQL limpio.");
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var actorExists = await SqlRouteAuthorizationLocks.AcquireAsync(db, request.ActorId, [business], cancellationToken);
        var resolvedOwner = business.OwnerAccountId;
        business = (await SqlRouteAuthorizationLocks.RevalidateOwnersAsync(db, [business], cancellationToken))[0];
        var read = await authorization.EvaluateReadForTransactionAsync(new(request.ActorId, ProtectedBusinessAction.Read,
            business.StudentId, business.State, business.OwnerAccountId, null, "Student"), cancellationToken);
        if (!read.Allowed)
        {
            audit.Stage(new SecurityEvent(actorExists ? request.ActorId : null, SecurityEventAction.BusinessReadDenied,
                SecurityEventOutcome.Denied, clock.UtcNow.ToUniversalTime())
            { TargetType = "Student", TargetId = business.StudentId.ToString("D"), AuthorizationBasis = read.AuthorizationBasis, Reason = read.ReasonCode.ToString() });
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new("permission_denied");
        }

        var hash = SHA256.HashData(Encoding.Unicode.GetBytes(request.IdempotencyKey));
        var resource = $"RUT05:operation:{request.ActorId:D}:{Convert.ToHexString(hash)}";
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DECLARE @result int;
            EXEC @result = sys.sp_getapplock @Resource={resource}, @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=-1;
            IF @result < 0 THROW 51000, 'No se obtuvo el bloqueo de operacion.', 1;
            """, cancellationToken);
        var candidates = await db.ActivityRetirementRecords.AsNoTracking()
            .Where(x => x.ActorId == request.ActorId && x.KeyHash == hash).ToListAsync(cancellationToken);
        var matches = candidates.Where(x => string.Equals(x.IdempotencyKey, request.IdempotencyKey, StringComparison.Ordinal)).ToArray();
        if (matches.Length > 1) throw new InvalidOperationException("Hay operaciones duplicadas.");
        if (matches.Length == 1)
        {
            var previous = matches[0];
            var same = previous.AssignmentId == request.AssignmentId &&
                string.Equals(previous.Reason, request.Reason, StringComparison.Ordinal);
            await transaction.CommitAsync(cancellationToken);
            return new(same ? "replayed" : "idempotency_conflict");
        }

        var mutation = await authorization.EvaluateForTransactionAsync(new(request.ActorId, ProtectedBusinessAction.Mutate,
            business.StudentId, business.State, business.OwnerAccountId, null, "Student"), cancellationToken);
        if (mutation.Allowed && resolvedOwner != business.OwnerAccountId)
            return new("authorization_unavailable");
        if (!mutation.Allowed)
        {
            audit.Stage(new SecurityEvent(actorExists ? request.ActorId : null, SecurityEventAction.BusinessMutationDecision,
                SecurityEventOutcome.Denied, clock.UtcNow.ToUniversalTime())
            { TargetType = "Student", TargetId = business.StudentId.ToString("D"), AuthorizationBasis = mutation.AuthorizationBasis, Reason = mutation.ReasonCode.ToString() });
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new("permission_denied");
        }

        // Los escritores de RUT-03 protegen primero el negocio y después la ruta y la asignación.
        var student = await db.Students.FromSqlInterpolated(
            $"SELECT * FROM [STUDENT] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {business.StudentId}")
            .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (student is null) return new("not_found");
        var route = await db.RouteAssignments.FromSqlInterpolated(
            $"SELECT * FROM [ROUTE_ASSIGNMENT] WITH (UPDLOCK, HOLDLOCK) WHERE [StudentId] = {business.StudentId} AND [Status] = 0")
            .SingleOrDefaultAsync(cancellationToken);
        var assignment = await db.ActivityAssignments.FromSqlInterpolated(
            $"SELECT * FROM [ACTIVITY_ASSIGNMENT] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {request.AssignmentId}")
            .SingleOrDefaultAsync(cancellationToken);
        if (assignment is null || assignment.StudentId != business.StudentId) return new("not_found");
        if (assignment.Status != 0) return new("assignment_already_retired");

        // El despachador debe adquirir primero los mismos bloqueos de negocio y asignación.
        var barrier = await db.ActivitySendAssignmentBarriers.FromSqlInterpolated(
            $"SELECT * FROM [ACTIVITY_SEND_ASSIGNMENT_BARRIER] WITH (UPDLOCK, HOLDLOCK) WHERE [AssignmentId] = {assignment.Id}")
            .SingleOrDefaultAsync(cancellationToken);
        if (barrier is not null)
        {
            var send = await db.ActivitySendRequests.FromSqlInterpolated(
                $"SELECT * FROM [ACTIVITY_SEND_REQUEST] WITH (UPDLOCK, HOLDLOCK) WHERE [OperationId] = {barrier.OperationId}")
                .SingleOrDefaultAsync(cancellationToken);
            if (send is null || send.AssignmentId != assignment.Id) return new("send_unavailable");
            var action = SendRetirementPolicy.Decide(send.State);
            if (action == RetirementSendAction.Wait) return new("send_in_progress");
            if (action != RetirementSendAction.CancelBeforeRetiring) return new("send_unavailable");
            send.State = "cancelled";
            send.UpdatedAtUtc = clock.UtcNow.ToUniversalTime();
            var resourceBarriers = await db.ActivitySendResourceBarriers.Where(item => item.OperationId == send.OperationId).ToListAsync(cancellationToken);
            db.ActivitySendResourceBarriers.RemoveRange(resourceBarriers);
            db.ActivitySendAssignmentBarriers.Remove(barrier);
        }

        RouteUnitLinkRow? link = null;
        if (route is not null)
            link = await db.RouteUnitLinks.SingleOrDefaultAsync(x => x.RouteAssignmentId == route.Id &&
                x.ActivityAssignmentId == assignment.Id, cancellationToken);
        var success = new SecurityEvent(request.ActorId, SecurityEventAction.ActivityAssignmentRetired,
            SecurityEventOutcome.Succeeded, clock.UtcNow.ToUniversalTime())
        { TargetType = "ActivityAssignment", TargetId = assignment.Id.ToString("D"), AuthorizationBasis = mutation.AuthorizationBasis };
        audit.Stage(new SecurityEvent(request.ActorId, SecurityEventAction.BusinessMutationDecision,
            SecurityEventOutcome.Succeeded, clock.UtcNow.ToUniversalTime())
        { TargetType = "Student", TargetId = business.StudentId.ToString("D"), AuthorizationBasis = mutation.AuthorizationBasis,
            Reason = mutation.ReasonCode.ToString(), CoverageId = mutation.CoverageId });
        audit.Stage(success);
        db.ActivityRetirementRecords.Add(new ActivityRetirementRecordRow
        {
            Id = Guid.NewGuid(), ActorId = request.ActorId, StudentId = business.StudentId,
            AssignmentId = assignment.Id, ActivityId = assignment.ActivityId, SecurityEventId = success.Id,
            KeyHash = hash, IdempotencyKey = request.IdempotencyKey, Reason = request.Reason,
            RouteAssignmentId = link?.RouteAssignmentId, RouteVersionId = link?.RouteVersionId,
            ConcreteUnitId = link?.ConcreteUnitId, RequirementUnitId = link?.RequirementUnitId
        });
        assignment.Status = 1;
        if (link is not null)
        {
            db.RouteUnitLinks.Remove(link);
            db.Entry(route!).Property(x => x.Status).IsModified = true;
        }
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new("retired");
    }
}
