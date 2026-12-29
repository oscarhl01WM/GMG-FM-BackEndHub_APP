using Hub.Business.RouteAssignments;

namespace Hub.Repositories.RouteAssignments;

/// <summary>Consulta resultados durables mediante el protocolo común de lectura autorizada.</summary>
public sealed class SqlRouteAssignmentOperationQuery(
    IEnumerable<IBatchRouteAssignmentProcessor> batchProcessors) : IRouteAssignmentOperationQuery
{
    public async Task<RouteOperationQueryResult> FindAsync(Guid actorId, Guid operationId, CancellationToken cancellationToken)
    {
        if (actorId == Guid.Empty || operationId == Guid.Empty) return new("invalid_input");
        var processors = batchProcessors.ToArray();
        if (processors.Length != 1) return new("operation_unavailable");

        // El procesador comprueba que la operación pertenece al actor y reautoriza la lectura por negocio.
        var result = await processors[0].GetResultAsync(actorId, operationId, cancellationToken);
        if (result is null || string.IsNullOrWhiteSpace(result.Code) || result.Items is null)
            return new("operation_unavailable");
        if (result.OperationId is null)
            return result.Code is "permission_denied" or "not_found" or "authorization_unavailable"
                ? new(result.Code) : new("operation_unavailable");
        if (result.OperationId != operationId) return new("operation_unavailable");
        if (result.Items.Any(item => item.StudentId == Guid.Empty || string.IsNullOrWhiteSpace(item.Code)
            || item.Status is not ("applied" or "already_assigned" or "skipped" or "failed")))
            return new("operation_unavailable");
        return new("ok", new RouteOperationView(operationId, result.Code,
            result.Items.Select(item => new RouteOperationItemView(item.StudentId, item.Status!, item.Code, item.Message)).ToArray()));
    }
}
