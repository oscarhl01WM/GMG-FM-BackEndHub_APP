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

/// <summary>Revalida cuentas y cobertura local; confirma auditoría y mutación juntas.</summary>
/// <remarks>El contexto cacheado se obtiene antes de la transacción y conserva la ventana hasta el siguiente refresco.</remarks>
public sealed class SqlRouteAssignmentMutationAuthorizer(
    HubDbContext db,
    BusinessAuthorizationService authorization,
    ITransactionalSecurityEventWriter audit,
    IClock clock) : IRouteAssignmentMutationAuthorizer
{
    public async Task<RouteMutationAuthorizationResult<T>> ExecuteAsync<T>(Guid actorId, AssignmentBusinessContext business,
        Func<CancellationToken, Task<T>> authorizedMutation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(authorizedMutation);
        return await ExecuteCoreAsync(actorId, business, null,
            async token => new RouteAuthorizedWork<T>(await authorizedMutation(token), true), cancellationToken);
    }

    public async Task<RouteMutationAuthorizationResult<T>> ExecuteWithDenialResultAsync<T>(Guid actorId,
        AssignmentBusinessContext business, RouteDenialOperationRequest request,
        Func<CancellationToken, Task<T>> authorizedMutation, CancellationToken cancellationToken)
    {
        if (request is null || request.PreviewId == Guid.Empty || string.IsNullOrWhiteSpace(request.IdempotencyKey))
            throw new ArgumentException("La solicitud de confirmación es inválida.", nameof(request));
        ArgumentNullException.ThrowIfNull(authorizedMutation);
        return await ExecuteCoreAsync(actorId, business, request,
            async token => new RouteAuthorizedWork<T>(await authorizedMutation(token), true), cancellationToken);
    }

    public async Task<RouteMutationAuthorizationResult<T>> ExecuteConfirmationAsync<T>(Guid actorId,
        AssignmentBusinessContext business, RouteDenialOperationRequest request,
        Func<CancellationToken, Task<RouteAuthorizedWork<T>>> authorizedWork, CancellationToken cancellationToken)
    {
        if (request is null || request.PreviewId == Guid.Empty || string.IsNullOrWhiteSpace(request.IdempotencyKey))
            throw new ArgumentException("La solicitud de confirmación es inválida.", nameof(request));
        ArgumentNullException.ThrowIfNull(authorizedWork);
        return await ExecuteCoreAsync(actorId, business, request, authorizedWork, cancellationToken);
    }

    private async Task<RouteMutationAuthorizationResult<T>> ExecuteCoreAsync<T>(Guid actorId, AssignmentBusinessContext business,
        RouteDenialOperationRequest? denialRequest, Func<CancellationToken, Task<RouteAuthorizedWork<T>>> authorizedMutation,
        CancellationToken cancellationToken)
    {
        if (actorId == Guid.Empty || business is null || business.StudentId == Guid.Empty ||
            business.OwnerAccountId == Guid.Empty || string.IsNullOrWhiteSpace(business.Revision))
            throw new ArgumentException("El contexto autorizado del negocio es inválido.");
        ArgumentNullException.ThrowIfNull(authorizedMutation);
        if (!db.Database.IsSqlServer()) throw new InvalidOperationException("Se requiere SQL Server.");
        if (db.Database.CurrentTransaction is not null || db.ChangeTracker.HasChanges())
            throw new InvalidOperationException("Se requiere un contexto limpio sin transacción previa.");

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        // El rango vacío de cobertura también queda protegido ante inserciones concurrentes.
        var actorExists = await SqlRouteAuthorizationLocks.AcquireAsync(db, actorId, [business], cancellationToken);
        var resolvedOwner = business.OwnerAccountId;
        business = (await SqlRouteAuthorizationLocks.RevalidateOwnersAsync(db, [business], cancellationToken))[0];
        var authorizationContext = new BusinessAuthorizationContext(actorId, ProtectedBusinessAction.Mutate,
            business.StudentId, business.State, business.OwnerAccountId, null, "Student");
        var decision = await authorization.EvaluateForTransactionAsync(authorizationContext, cancellationToken);
        var dependenciesUnavailable = decision.ReasonCode == AuthorizationReasonCode.BusinessStateUnavailable ||
            (decision.ReasonCode == AuthorizationReasonCode.OwnerNotResolved && business.OwnerLookupUnavailable);
        if (decision.Allowed && resolvedOwner != business.OwnerAccountId)
            throw new InvalidOperationException("La correspondencia de cartera cambió; se requiere nueva revisión.");
        T? value = default;
        var assignmentApplied = false;
        Guid? denialOperationId = null;
        if (decision.Allowed)
        {
            var work = await authorizedMutation(cancellationToken);
            value = work.Value;
            assignmentApplied = work.AssignmentApplied;
            if (db.ChangeTracker.Entries().Any(x => (x.Entity is UserAccount or Hub.Models.Coverages.Coverage) &&
                (x.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)))
                throw new InvalidOperationException("La mutación no puede modificar permisos ni coberturas.");
            var finalDecision = await authorization.EvaluateForTransactionAsync(authorizationContext, cancellationToken);
            if (!finalDecision.Allowed || finalDecision.AuthorizationBasis != decision.AuthorizationBasis ||
                finalDecision.CoverageId != decision.CoverageId)
                throw new InvalidOperationException("La autorización cambió durante la mutación.");
        }
        else if (denialRequest is not null && actorExists)
            denialOperationId = await StageDenialResultAsync(actorId, business.StudentId, denialRequest, dependenciesUnavailable, cancellationToken);
        if (db.Database.CurrentTransaction?.TransactionId != transaction.TransactionId)
            throw new InvalidOperationException("La mutación debe conservar la transacción original.");
        if (!decision.Allowed || assignmentApplied)
            audit.Stage(new SecurityEvent(actorExists ? actorId : null, SecurityEventAction.BusinessMutationDecision,
                decision.Allowed ? SecurityEventOutcome.Succeeded : SecurityEventOutcome.Denied, clock.UtcNow.ToUniversalTime())
            {
                TargetType = "Student", TargetId = business.StudentId.ToString("D"),
                AuthorizationBasis = decision.AuthorizationBasis, Reason = decision.ReasonCode.ToString(),
                CoverageId = decision.CoverageId
            });
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new RouteMutationAuthorizationResult<T>(decision, value)
        { DenialOperationId = denialOperationId, DependenciesUnavailable = dependenciesUnavailable };
    }

    private async Task<Guid?> StageDenialResultAsync(Guid actorId, Guid studentId, RouteDenialOperationRequest request,
        bool dependenciesUnavailable, CancellationToken token)
    {
        var operations = new RouteAssignmentOperationRepository(db);
        var existing = await operations.FindForUpdateAsync(actorId, request.IdempotencyKey, token);
        var fingerprint = $"v1:{request.PreviewId:D}:{(request.ConfirmReplacement ? "1" : "0")}";
        // No revelar ni modificar una operación anterior cuando ya no existe autorización.
        if (existing is not null && !existing.Matches(actorId, request.PreviewId, request.IdempotencyKey, fingerprint))
            return null;
        var preview = await new RoutePreviewRepository(db).FindForUpdateAsync(request.PreviewId, actorId, token);
        if (preview is null || preview.IsInvalidated ||
            preview.Businesses.All(x => x.StudentId != studentId) ||
            (existing is null && preview.Businesses.Count != 1))
            return null;
        var operation = existing ?? new RouteAssignmentOperation(Guid.NewGuid(), request.PreviewId, actorId,
            request.IdempotencyKey, fingerprint, [studentId]);
        var item = operation.Items.SingleOrDefault(x => x.StudentId == studentId);
        if (item is null) return null;
        var code = dependenciesUnavailable ? "authorization_unavailable" : "permission_denied";
        if (item.Status != RouteAssignmentOperationItemStatus.Pending)
            return item.Code == code ? operation.Id : null;
        operation.RecordResult(studentId, code == "permission_denied"
            ? RouteAssignmentOperationItemStatus.Skipped : RouteAssignmentOperationItemStatus.Failed,
            code, "No fue posible autorizar la asignación.");
        await operations.StageAsync(operation, token);
        return operation.Id;
    }
}
