using System.Data;
using Hub.Business.Authorization;
using Hub.Business.Identity;
using Hub.Business.RouteAssignments;
using Hub.Models.Enums;
using Hub.Models.Identity;
using Hub.Models.RouteAssignments;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Hub.Repositories.RouteAssignments;

/// <summary>Procesa cada negocio en un contexto y transacción independientes.</summary>
public sealed class SqlBatchRouteAssignmentProcessor(IServiceScopeFactory scopes) : IBatchRouteAssignmentProcessor
{
    public async Task<BatchRouteStart> StartAsync(BatchRouteConfirmationRequest request, CancellationToken token)
    {
        using var scope = scopes.CreateScope();
        if (scope.ServiceProvider.GetServices<IAssignmentBusinessContextSource>().Count() != 1)
            return new("authorization_unavailable", null, []);
        return await scope.ServiceProvider.GetRequiredService<IBatchRouteOperationStarter>().StartAsync(request, token);
    }

    public async Task<BatchRouteStep> ProcessBusinessAsync(Guid actorId, Guid operationId, Guid studentId, CancellationToken token)
    {
        try
        {
            using var scope = scopes.CreateScope();
            var services = scope.ServiceProvider;
            var identity = await IdentityAsync(services.GetRequiredService<HubDbContext>(), actorId, operationId, studentId, token);
            if (identity is null) throw new InvalidOperationException("Operación no disponible.");
            if (identity.FinalCode is not null) return new(identity.FinalCode, IsGlobalConflict(identity.FinalCode));
            var source = services.GetRequiredService<IAssignmentBusinessContextSource>();
            AssignmentBusinessContext? business;
            try { business = await source.FindCurrentAsync(actorId, studentId, token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception) { business = null; }
            business ??= new(studentId, BusinessLifecycleState.Unknown, null, "unavailable", OwnerLookupUnavailable: true);
            if (business.StudentId != studentId) throw new InvalidOperationException("Contexto inconsistente.");
            var executor = services.GetRequiredService<IRouteAssignmentConfirmationExecutor>();
            var result = await executor.ConfirmAsync(new(actorId, identity.PreviewId, identity.Key, identity.Replace), business, token);
            if (result.Code is "confirmation_unavailable" or "operation_unavailable" or "review_unavailable")
                throw new InvalidOperationException("No se pudo procesar el negocio.");
            return new(result.Code, IsGlobalConflict(result.Code));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { throw new BatchBusinessException(); }
    }

    public async Task RecordFailureAsync(Guid actorId, Guid operationId, Guid studentId, CancellationToken token)
    {
        using var scope = scopes.CreateScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<HubDbContext>();
        var identity = await IdentityAsync(db, actorId, operationId, studentId, token)
            ?? throw new InvalidOperationException("Operación no disponible.");
        AssignmentBusinessContext? business;
        try { business = await services.GetRequiredService<IAssignmentBusinessContextSource>().FindCurrentAsync(actorId, studentId, token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { business = null; }
        business ??= new(studentId, BusinessLifecycleState.Unknown, null, "unavailable", OwnerLookupUnavailable: true);
        if (business.StudentId != studentId) throw new InvalidOperationException("Contexto inconsistente.");
        var authorizer = services.GetRequiredService<IRouteAssignmentMutationAuthorizer>();
        var operations = services.GetRequiredService<IRouteAssignmentOperationRepository>();
        await authorizer.ExecuteConfirmationAsync(actorId, business,
            new(identity.PreviewId, identity.Key, identity.Replace), async ct =>
            {
                var operation = await operations.FindByIdForUpdateAsync(actorId, operationId, ct)
                    ?? throw new InvalidOperationException("Operación no disponible.");
                var item = operation.Items.SingleOrDefault(x => x.StudentId == studentId)
                    ?? throw new InvalidOperationException("Negocio no disponible.");
                if (item.Status == RouteAssignmentOperationItemStatus.Pending)
                {
                    operation.RecordResult(studentId, RouteAssignmentOperationItemStatus.Failed,
                        "confirmation_failed", "No fue posible completar la asignación.");
                    await operations.StageAsync(operation, ct);
                }
                return new RouteAuthorizedWork<bool>(true, false);
            }, token);
    }

    public async Task<BatchRouteResult> GetResultAsync(Guid actorId, Guid operationId, CancellationToken token)
    {
        using var scope = scopes.CreateScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<HubDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
        var actorExists = await SqlRouteAuthorizationLocks.AcquireAsync(db, actorId, [], token);
        var decision = await services.GetRequiredService<BusinessAuthorizationService>().EvaluateReadForTransactionAsync(
            new(actorId, ProtectedBusinessAction.Read, null, BusinessLifecycleState.Unknown, null, null, "Student"), token);
        if (!decision.Allowed)
        {
            services.GetRequiredService<ITransactionalSecurityEventWriter>().Stage(new SecurityEvent(
                actorExists ? actorId : null, SecurityEventAction.BusinessReadDenied, SecurityEventOutcome.Denied,
                services.GetRequiredService<IClock>().UtcNow.ToUniversalTime())
            { TargetType = "Student", AuthorizationBasis = decision.AuthorizationBasis, Reason = decision.ReasonCode.ToString() });
            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            return new(null, "permission_denied", []);
        }
        var operation = await services.GetRequiredService<IRouteAssignmentOperationRepository>()
            .FindByIdForUpdateAsync(actorId, operationId, token);
        if (operation is null) return new(null, "operation_unavailable", []);
        var preview = await services.GetRequiredService<IRoutePreviewRepository>()
            .FindForUpdateAsync(operation.PreviewId, actorId, token);
        if (preview is null || !preview.Businesses.Select(x => x.StudentId).Concat((preview.Omissions ?? []).Select(x => x.StudentId))
            .ToHashSet().SetEquals(operation.Items.Select(x => x.StudentId)))
            return new(null, "operation_unavailable", []);
        foreach (var item in operation.Items)
        {
            var itemDecision = await services.GetRequiredService<BusinessAuthorizationService>().EvaluateReadForTransactionAsync(
                new(actorId, ProtectedBusinessAction.Read, item.StudentId, BusinessLifecycleState.Unknown, null, null, "Student"), token);
            if (!itemDecision.Allowed)
            {
                services.GetRequiredService<ITransactionalSecurityEventWriter>().Stage(new SecurityEvent(
                    actorExists ? actorId : null, SecurityEventAction.BusinessReadDenied, SecurityEventOutcome.Denied,
                    services.GetRequiredService<IClock>().UtcNow.ToUniversalTime())
                { TargetType = "Student", TargetId = item.StudentId.ToString("D"), AuthorizationBasis = itemDecision.AuthorizationBasis,
                    Reason = itemDecision.ReasonCode.ToString() });
                await db.SaveChangesAsync(token);
                await transaction.CommitAsync(token);
                return new(null, "permission_denied", []);
            }
        }
        var code = preview.IsInvalidated ? "review_changed" :
            operation.Status == RouteAssignmentOperationStatus.Completed ? "completed" : "processing";
        var items = operation.Items.Where(x => x.Status != RouteAssignmentOperationItemStatus.Pending)
            .Select(x => new BatchRouteItemResult(x.StudentId, x.Code!, x.Status switch
            {
                RouteAssignmentOperationItemStatus.Applied => "applied",
                RouteAssignmentOperationItemStatus.AlreadyAssigned => "already_assigned",
                RouteAssignmentOperationItemStatus.Skipped => "skipped",
                RouteAssignmentOperationItemStatus.Failed => "failed",
                _ => throw new InvalidOperationException("Estado de resultado inválido.")
            }, x.Message)).ToArray();
        await transaction.CommitAsync(token);
        return new(operation.Id, code, items);
    }

    private static async Task<BatchIdentity?> IdentityAsync(HubDbContext db, Guid actorId, Guid operationId,
        Guid studentId, CancellationToken token)
    {
        var row = await db.RouteAssignmentOperations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == operationId && x.ActorId == actorId, token);
        if (row is null) return null;
        var item = await db.RouteAssignmentOperationItems.AsNoTracking().SingleOrDefaultAsync(x =>
            x.OperationId == operationId && x.StudentId == studentId, token);
        if (item is null) return null;
        var no = BatchRouteOperationPolicy.Fingerprint(new(actorId, row.PreviewId, row.IdempotencyKey, false));
        var yes = BatchRouteOperationPolicy.Fingerprint(new(actorId, row.PreviewId, row.IdempotencyKey, true));
        if (row.RequestFingerprint != no && row.RequestFingerprint != yes) return null;
        if (!Enum.IsDefined(typeof(RouteAssignmentOperationItemStatus), item.Status)) return null;
        return new(row.PreviewId, row.IdempotencyKey, row.RequestFingerprint == yes,
            item.Status == (int)RouteAssignmentOperationItemStatus.Pending ? null : item.Code ?? throw new InvalidOperationException("Falta el resultado."));
    }

    private static bool IsGlobalConflict(string code) => code is "route_changed" or "empty_route" or
        "duplicate_route_activity" or "route_activity_hidden" or "activity_configuration_invalid" or "catalog_changed";
    private sealed record BatchIdentity(Guid PreviewId, string Key, bool Replace, string? FinalCode);
}
