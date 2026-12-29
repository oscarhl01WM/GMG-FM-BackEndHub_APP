using Hub.Models.RouteAssignments;

namespace Hub.Business.RouteAssignments;

public sealed record BatchRouteConfirmationRequest(Guid ActorId, Guid PreviewId, string IdempotencyKey, bool ConfirmReplacement);
public sealed record BatchRouteStart(string Code, Guid? OperationId, IReadOnlyList<Guid> StudentIds);
public sealed record BatchRouteStep(string Code, bool StopRemaining);
public sealed record BatchRouteItemResult(Guid StudentId, string Code, string? Status = null, string? Message = null);
public sealed record BatchRouteResult(Guid? OperationId, string Code, IReadOnlyList<BatchRouteItemResult> Items);

/// <summary>Fija la identidad y los negocios de un lote antes de procesar cada transacción.</summary>
public interface IBatchRouteOperationStarter
{
    Task<BatchRouteStart> StartAsync(BatchRouteConfirmationRequest request, CancellationToken cancellationToken);
}

public static class BatchRouteOperationPolicy
{
    public static string Fingerprint(BatchRouteConfirmationRequest request) =>
        $"v1:{request.PreviewId:D}:{(request.ConfirmReplacement ? "1" : "0")}";

    public static bool IsValid(BatchRouteConfirmationRequest? request) => request is not null &&
        request.ActorId != Guid.Empty && request.PreviewId != Guid.Empty && !string.IsNullOrWhiteSpace(request.IdempotencyKey);

    public static RouteAssignmentOperationItemStatus OmissionStatus(string code) =>
        code is "business_ineligible" or "permission_denied" ? RouteAssignmentOperationItemStatus.Skipped : RouteAssignmentOperationItemStatus.Failed;
}

/// <summary>Fallo aislado del negocio cuya transacción ya fue revertida.</summary>
public sealed class BatchBusinessException : Exception
{
    public BatchBusinessException() : base("No fue posible procesar el negocio.") { }
}

/// <summary>Puerto candidato para identidad de operación y transacciones independientes por negocio.</summary>
/// <remarks>No registrar un proveedor hasta implementar persistencia, permisos y bloqueos reales.</remarks>
public interface IBatchRouteAssignmentProcessor
{
    /// <summary>Obtiene o crea de forma idempotente la operación y la selección fijada para el actor.</summary>
    /// <remarks>Una operación existente, incluso finalizada, devuelve "ready" y su selección original; un conflicto devuelve otro código.</remarks>
    Task<BatchRouteStart> StartAsync(BatchRouteConfirmationRequest request, CancellationToken cancellationToken);
    /// <summary>Serializa y procesa un negocio: cambio, resultado y auditoría se confirman juntos.</summary>
    /// <remarks>Al detener por cambio global debe invalidar la revisión de forma durable antes de devolver el resultado;
    /// las ejecuciones concurrentes deben respetar esa invalidación antes de confirmar otro negocio. Solo puede lanzar
    /// <see cref="BatchBusinessException"/> después de revertir de forma confirmada el negocio afectado.</remarks>
    Task<BatchRouteStep> ProcessBusinessAsync(Guid actorId, Guid operationId, Guid studentId, CancellationToken cancellationToken);
    /// <summary>Registra un fallo sin sobrescribir un resultado confirmado por otra ejecución.</summary>
    Task RecordFailureAsync(Guid actorId, Guid operationId, Guid studentId, CancellationToken cancellationToken);
    /// <summary>Devuelve únicamente resultados durables cuya consulta esté autorizada para el actor.</summary>
    Task<BatchRouteResult> GetResultAsync(Guid actorId, Guid operationId, CancellationToken cancellationToken);
}

/// <summary>Coordina negocios sin envolver el lote en una única transacción.</summary>
public sealed class BatchRouteAssignmentService(IBatchRouteAssignmentProcessor processor)
{
    public async Task<BatchRouteResult> ConfirmAsync(BatchRouteConfirmationRequest request, CancellationToken cancellationToken)
    {
        if (!BatchRouteOperationPolicy.IsValid(request)) return new(null, "invalid_input", []);
        var start = await processor.StartAsync(request, cancellationToken);
        if (start is null || string.IsNullOrWhiteSpace(start.Code)) return new(null, "operation_unavailable", []);
        if (start.Code != "ready") return new(start.OperationId, start.Code, []);
        if (start.OperationId is not Guid operationId || operationId == Guid.Empty || start.StudentIds is null)
            return new(null, "operation_unavailable", []);
        var students = start.StudentIds.ToArray();
        if (students.Length == 0 || students.Contains(Guid.Empty) || students.Distinct().Count() != students.Length)
            return new(null, "operation_unavailable", []);

        // Se fija el conjunto antes de comenzar; el proveedor serializa cada negocio y evita reejecuciones.
        foreach (var studentId in students)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var step = await processor.ProcessBusinessAsync(request.ActorId, operationId, studentId, cancellationToken);
                if (step is null || string.IsNullOrWhiteSpace(step.Code)) throw new InvalidOperationException("Resultado no disponible.");
                if (step.Code is "route_changed" or "route_activity_hidden" or "activity_configuration_invalid" or "catalog_changed"
                    && !step.StopRemaining) throw new InvalidOperationException("La revisión global no se invalidó.");
                if (step.StopRemaining) break;
            }
            catch (BatchBusinessException)
            {
                // El proveedor debe haber revertido el negocio antes de registrar un fallo durable.
                await processor.RecordFailureAsync(request.ActorId, operationId, studentId, cancellationToken);
            }
        }
        return await processor.GetResultAsync(request.ActorId, operationId, cancellationToken);
    }
}
