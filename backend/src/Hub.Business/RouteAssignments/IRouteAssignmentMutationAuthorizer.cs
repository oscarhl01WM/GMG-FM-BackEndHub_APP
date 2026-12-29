using Hub.Business.Authorization;

namespace Hub.Business.RouteAssignments;

public sealed record RouteMutationAuthorizationResult<T>(AuthorizationDecision Decision, T? Value)
{
    public Guid? DenialOperationId { get; init; }
    public bool DependenciesUnavailable { get; init; }
}

public sealed record RouteDenialOperationRequest(Guid PreviewId, string IdempotencyKey, bool ConfirmReplacement);
public sealed record RouteAuthorizedWork<T>(T Value, bool AssignmentApplied);

/// <summary>Evalúa el acceso y confirma la mutación con su auditoría en una transacción.</summary>
/// <remarks>El contexto debe obtenerse de la fuente autoritativa antes de iniciar SQL; no se acepta desde la interfaz.</remarks>
public interface IRouteAssignmentMutationAuthorizer
{
    Task<RouteMutationAuthorizationResult<T>> ExecuteAsync<T>(Guid actorId, AssignmentBusinessContext business,
        Func<CancellationToken, Task<T>> authorizedMutation, CancellationToken cancellationToken);
    Task<RouteMutationAuthorizationResult<T>> ExecuteWithDenialResultAsync<T>(Guid actorId, AssignmentBusinessContext business,
        RouteDenialOperationRequest request, Func<CancellationToken, Task<T>> authorizedMutation,
        CancellationToken cancellationToken);
    Task<RouteMutationAuthorizationResult<T>> ExecuteConfirmationAsync<T>(Guid actorId, AssignmentBusinessContext business,
        RouteDenialOperationRequest request, Func<CancellationToken, Task<RouteAuthorizedWork<T>>> authorizedWork,
        CancellationToken cancellationToken);
}
