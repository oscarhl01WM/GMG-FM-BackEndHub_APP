using System.Data;
using Hub.Business.Authorization;
using Hub.Business.Identity;
using Hub.Business.RouteAssignments;
using Hub.Models.Enums;
using Hub.Models.Identity;
using Hub.Models.RouteAssignments;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hub.Repositories.RouteAssignments;

/// <summary>Reautoriza cada negocio antes de devolver un resultado durable del actor.</summary>
public sealed class SqlRouteAssignmentOperationQuery(
    HubDbContext db,
    IEnumerable<IAssignmentBusinessContextSource> businessSources,
    IRouteAssignmentOperationRepository operations,
    BusinessAuthorizationService authorization,
    ITransactionalSecurityEventWriter audit,
    IClock clock,
    IEnumerable<IBatchRouteAssignmentProcessor>? batchProcessors = null) : IRouteAssignmentOperationQuery
{
    public async Task<RouteOperationQueryResult> FindAsync(Guid actorId, Guid operationId, CancellationToken cancellationToken)
    {
        if (actorId == Guid.Empty || operationId == Guid.Empty) return new("invalid_input");
        var sources = businessSources.ToArray();
        if (sources.Length != 1) return new("authorization_unavailable");
        if (!db.Database.IsSqlServer() || db.Database.CurrentTransaction is not null || db.ChangeTracker.HasChanges())
            throw new InvalidOperationException("La consulta requiere un contexto SQL limpio.");

        var identity = await db.RouteAssignmentOperations.AsNoTracking()
            .Where(x => x.Id == operationId && x.ActorId == actorId)
            .Select(x => new { x.IdempotencyKey, x.PreviewId }).SingleOrDefaultAsync(cancellationToken);
        if (identity is null) return new("not_found");
        var studentIds = await db.RouteAssignmentOperationItems.AsNoTracking().Where(x => x.OperationId == operationId)
            .Select(x => x.StudentId).OrderBy(x => x).ToArrayAsync(cancellationToken);
        if (studentIds.Length == 0 || studentIds.Contains(Guid.Empty)) return new("operation_unavailable");

        var hasOmissions = await db.RoutePreviewBusinesses.AsNoTracking().AnyAsync(x =>
            x.PreviewId == identity.PreviewId && x.OmissionCode != null,
            cancellationToken);
        if (studentIds.Length > 1 || hasOmissions)
        {
            var processors = batchProcessors?.ToArray() ?? [];
            if (processors.Length != 1) return new("operation_unavailable");
            var batch = await processors[0].GetResultAsync(actorId, operationId, cancellationToken);
            if (batch.OperationId != operationId) return new(batch.Code);
            return new("ok", new RouteOperationView(operationId, batch.Code,
                batch.Items.Select(x => new RouteOperationItemView(x.StudentId, x.Status ?? "failed", x.Code, x.Message)).ToArray()));
        }

        // CRM se consulta antes de adquirir bloqueos SQL. Su frescura queda sujeta al contrato de la fuente.
        var contexts = new List<AssignmentBusinessContext>(studentIds.Length);
        foreach (var studentId in studentIds)
        {
            AssignmentBusinessContext? business;
            try { business = await sources[0].FindCurrentAsync(actorId, studentId, cancellationToken); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception) { return new("authorization_unavailable"); }
            if (business is null || business.StudentId != studentId || business.OwnerAccountId == Guid.Empty ||
                business.State == BusinessLifecycleState.Unknown || string.IsNullOrWhiteSpace(business.Revision))
                return new("authorization_unavailable");
            contexts.Add(business);
        }
        if (db.ChangeTracker.HasChanges()) throw new InvalidOperationException("La fuente dejó cambios pendientes.");
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var actorExists = await SqlRouteAuthorizationLocks.AcquireAsync(db, actorId, contexts, cancellationToken);
        var authorizedContexts = await SqlRouteAuthorizationLocks.RevalidateOwnersAsync(db, contexts, cancellationToken);
        var ownerChanged = contexts.Where((context, index) =>
            context.OwnerAccountId != authorizedContexts[index].OwnerAccountId).Any();
        foreach (var business in authorizedContexts)
        {
            var context = new BusinessAuthorizationContext(actorId, ProtectedBusinessAction.Mutate,
                business.StudentId, business.State, business.OwnerAccountId, null, "Student");
            var decision = await authorization.EvaluateForTransactionAsync(context, cancellationToken);
            if (!decision.Allowed)
            {
                audit.Stage(new SecurityEvent(actorExists ? actorId : null, SecurityEventAction.BusinessReadDenied,
                    SecurityEventOutcome.Denied, clock.UtcNow.ToUniversalTime())
                {
                    TargetType = "Student", TargetId = business.StudentId.ToString("D"),
                    AuthorizationBasis = decision.AuthorizationBasis, Reason = decision.ReasonCode.ToString()
                });
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return new(business.OwnerLookupUnavailable && decision.ReasonCode == AuthorizationReasonCode.OwnerNotResolved
                    ? "authorization_unavailable" : "permission_denied");
            }
        }
        if (ownerChanged) return new("authorization_unavailable");

        var operation = await operations.FindForUpdateAsync(actorId, identity.IdempotencyKey, cancellationToken);
        if (operation is null || operation.Id != operationId ||
            !studentIds.ToHashSet().SetEquals(operation.Items.Select(x => x.StudentId)))
            return new("operation_unavailable");
        // La cobertura también puede vencer por cambio de fecha mientras se procesa la consulta.
        foreach (var business in authorizedContexts)
        {
            var finalDecision = await authorization.EvaluateForTransactionAsync(new BusinessAuthorizationContext(actorId,
                ProtectedBusinessAction.Mutate, business.StudentId, business.State, business.OwnerAccountId, null, "Student"),
                cancellationToken);
            if (!finalDecision.Allowed)
            {
                audit.Stage(new SecurityEvent(actorExists ? actorId : null, SecurityEventAction.BusinessReadDenied,
                    SecurityEventOutcome.Denied, clock.UtcNow.ToUniversalTime())
                {
                    TargetType = "Student", TargetId = business.StudentId.ToString("D"),
                    AuthorizationBasis = finalDecision.AuthorizationBasis, Reason = finalDecision.ReasonCode.ToString()
                });
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return new(business.OwnerLookupUnavailable && finalDecision.ReasonCode == AuthorizationReasonCode.OwnerNotResolved
                    ? "authorization_unavailable" : "permission_denied");
            }
        }
        var result = new RouteOperationView(operation.Id,
            operation.Status == RouteAssignmentOperationStatus.Completed ? "completed" : "processing",
            operation.Items.Select(x => new RouteOperationItemView(x.StudentId, Status(x.Status), x.Code, x.Message)).ToArray());
        await transaction.CommitAsync(cancellationToken);
        return new("ok", result);
    }

    private static string Status(RouteAssignmentOperationItemStatus status) => status switch
    {
        RouteAssignmentOperationItemStatus.Pending => "pending",
        RouteAssignmentOperationItemStatus.Applied => "applied",
        RouteAssignmentOperationItemStatus.AlreadyAssigned => "already_assigned",
        RouteAssignmentOperationItemStatus.Skipped => "skipped",
        RouteAssignmentOperationItemStatus.Failed => "failed",
        _ => throw new InvalidOperationException("Estado de resultado inválido.")
    };
}
