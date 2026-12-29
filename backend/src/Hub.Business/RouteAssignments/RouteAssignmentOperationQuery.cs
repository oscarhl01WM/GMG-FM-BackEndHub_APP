namespace Hub.Business.RouteAssignments;

public sealed record RouteOperationItemView(Guid StudentId, string Status, string? Code, string? Message);
public sealed record RouteOperationView(Guid OperationId, string Status, IReadOnlyList<RouteOperationItemView> Items);
public sealed record RouteOperationQueryResult(string Code, RouteOperationView? Operation = null);

/// <summary>Consulta el resultado de una operación propia con autorización vigente por negocio.</summary>
public interface IRouteAssignmentOperationQuery
{
    Task<RouteOperationQueryResult> FindAsync(Guid actorId, Guid operationId, CancellationToken cancellationToken);
}
