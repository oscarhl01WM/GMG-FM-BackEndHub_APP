namespace Hub.Business.RouteAssignments;

/// <summary>Solicitud de retiro; el actor se obtiene de la sesión y no del cuerpo HTTP.</summary>
public sealed record ActivityRetirementRequest(Guid ActorId, Guid AssignmentId, string IdempotencyKey, string? Reason);

/// <summary>Resultado seguro para traducir al contrato HTTP de la funcionalidad.</summary>
public sealed record ActivityRetirementResult(string Code);

/// <summary>Obtiene la identidad del negocio de una asignación visible para el actor.</summary>
/// <remarks>Una asignación no visible se trata como inexistente; un fallo de fuente debe informarse como fallo.</remarks>
public interface IActivityRetirementAssignmentLookup
{
    Task<Guid?> FindStudentIdAsync(Guid actorId, Guid assignmentId, CancellationToken cancellationToken);
}

/// <summary>Confirma o recupera una operación de retiro contra las fuentes autoritativas.</summary>
/// <remarks>
/// La implementación debe autorizar la mutación dentro de la transacción, coordinar todos los escritores,
/// conservar auditoría y resultado idempotente, y reautorizar una recuperación sin repetir el cambio.
/// La presencia de este contrato no habilita por sí sola el retiro ni sustituye la validación SQL.
/// </remarks>
public interface IActivityRetirementExecutor
{
    Task<ActivityRetirementResult> ExecuteAsync(ActivityRetirementRequest request,
        AssignmentBusinessContext business, CancellationToken cancellationToken);
}
