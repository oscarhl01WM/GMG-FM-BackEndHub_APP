using Hub.Models.RouteAssignments;

namespace Hub.Business.RouteAssignments;

public sealed record RouteConfirmationRequest(Guid ActorId, Guid PreviewId, string IdempotencyKey, bool ConfirmReplacement);
public sealed record RouteConfirmationResult(Guid? OperationId, string Code);
public sealed record RouteConfirmationCurrentState(RoutePreviewDraft Current, bool? IsAuthorized, Guid? CurrentRouteVersionId);

/// <summary>Contrato candidato de transacción; no existe todavía implementación productiva.</summary>
/// <remarks>Debe preparar lecturas remotas antes de abrir la transacción SQL, serializar actor/clave y aplicar commit o rollback al callback.</remarks>
public interface IRouteConfirmationTransactionRunner
{
    Task<T> ExecuteAsync<T>(RouteConfirmationRequest request, Func<IRouteConfirmationTransaction, CancellationToken, Task<T>> action,
        CancellationToken cancellationToken);
}

/// <summary>Operaciones que deben compartir la transacción y el protocolo de bloqueos acordado.</summary>
public interface IRouteConfirmationTransaction
{
    /// <summary>Serializa actor y clave hasta commit o rollback, incluso cuando la operación aún no existe.</summary>
    Task<RouteAssignmentOperation?> FindOperationForUpdateAsync(Guid actorId, string key, CancellationToken cancellationToken);
    /// <summary>Revalida acceso actual antes de devolver el resultado de una operación previa.</summary>
    Task<bool?> CanReadOperationAsync(Guid actorId, Guid studentId, CancellationToken cancellationToken);
    Task<RoutePreviewDraft?> FindPreviewForActorAsync(Guid actorId, Guid previewId, CancellationToken cancellationToken);
    /// <summary>Relee y autoriza con las garantías de ruta, catálogo y asignaciones antes del guardado, sin E/S remota bajo bloqueos SQL.</summary>
    /// <remarks>El proveedor debe conservar la decisión y base de autorización necesarias para la auditoría transaccional.</remarks>
    Task<RouteConfirmationCurrentState> ReadForUpdateAsync(RoutePreviewDraft reviewed, CancellationToken cancellationToken);
    /// <summary>Guarda operación y resultado en la transacción vigente.</summary>
    Task SaveOperationAsync(RouteAssignmentOperation operation, CancellationToken cancellationToken);
    /// <summary>Guarda una denegación durable sin registrar una mutación exitosa.</summary>
    Task AuditDenialAsync(Guid actorId, Guid studentId, CancellationToken cancellationToken);
    /// <summary>Aplica asignación y auditoría exitosa en la misma transacción; captura configuración vigente para las nuevas.</summary>
    Task ApplyAndAuditAsync(RouteConfirmationPlan plan, CancellationToken cancellationToken);
}

/// <summary>Orquesta una confirmación individual usando únicamente una transacción suministrada.</summary>
/// <remarks>No registrar hasta disponer de fuentes autorizadas, implementación SQL y validación de concurrencia.</remarks>
public sealed class RouteConfirmationService(IRouteConfirmationTransactionRunner runner, RouteConfirmationPlanBuilder builder)
{
    public Task<RouteConfirmationResult> ConfirmAsync(RouteConfirmationRequest request, CancellationToken cancellationToken)
    {
        if (request is null || request.ActorId == Guid.Empty || request.PreviewId == Guid.Empty ||
            string.IsNullOrWhiteSpace(request.IdempotencyKey))
            return Task.FromResult(new RouteConfirmationResult(null, "invalid_input"));
        return runner.ExecuteAsync(request, (transaction, token) => ConfirmInTransactionAsync(transaction, request, token), cancellationToken);
    }

    private async Task<RouteConfirmationResult> ConfirmInTransactionAsync(IRouteConfirmationTransaction transaction,
        RouteConfirmationRequest request, CancellationToken token)
    {
        // La solicitud individual solo contiene revisión y decisión de reemplazo; la clave se compara literalmente.
        var fingerprint = $"v1:{request.PreviewId:D}:{(request.ConfirmReplacement ? "1" : "0")}";
        var operation = await transaction.FindOperationForUpdateAsync(request.ActorId, request.IdempotencyKey, token);
        if (operation is not null)
        {
            if (operation.ActorId != request.ActorId) return new(null, "operation_unavailable");
            if (operation.Items.Count != 1) return new(null, "operation_unavailable");
            var canRead = await transaction.CanReadOperationAsync(request.ActorId, operation.Items[0].StudentId, token);
            if (canRead is null) return new(null, "authorization_unavailable");
            if (canRead != true) return new(null, "permission_denied");
            if (!operation.Matches(request.ActorId, request.PreviewId, request.IdempotencyKey, fingerprint))
                return new(operation.Id, "idempotency_conflict");
            var item = operation.Items[0];
            if (item.Status != RouteAssignmentOperationItemStatus.Pending) return new(operation.Id, item.Code!);
        }

        var reviewed = await transaction.FindPreviewForActorAsync(request.ActorId, request.PreviewId, token);
        if (reviewed is null || reviewed.ActorId != request.ActorId || reviewed.StudentId == Guid.Empty)
            return new(null, "review_unavailable");
        if (operation is not null && operation.Items[0].StudentId != reviewed.StudentId)
            return new(null, "operation_unavailable");
        operation ??= new RouteAssignmentOperation(Guid.NewGuid(), request.PreviewId, request.ActorId,
            request.IdempotencyKey, fingerprint, [reviewed.StudentId]);

        var current = await transaction.ReadForUpdateAsync(reviewed, token);
        var result = builder.Build(new(request.ActorId, reviewed, current.Current, current.IsAuthorized,
            current.CurrentRouteVersionId, request.ConfirmReplacement));
        if (result.Plan is not null)
        {
            await transaction.ApplyAndAuditAsync(result.Plan, token);
            operation.RecordResult(reviewed.StudentId, RouteAssignmentOperationItemStatus.Applied, "applied", "Ruta asignada.");
        }
        else
        {
            if (result.Code == "permission_denied") await transaction.AuditDenialAsync(request.ActorId, reviewed.StudentId, token);
            var status = result.Code == "already_assigned" ? RouteAssignmentOperationItemStatus.AlreadyAssigned :
                result.Code is "authorization_unavailable" or "review_unavailable" ? RouteAssignmentOperationItemStatus.Failed :
                RouteAssignmentOperationItemStatus.Skipped;
            operation.RecordResult(reviewed.StudentId, status, result.Code, "No se aplicaron cambios.");
        }
        await transaction.SaveOperationAsync(operation, token);
        return new(operation.Id, operation.Items[0].Code!);
    }
}
