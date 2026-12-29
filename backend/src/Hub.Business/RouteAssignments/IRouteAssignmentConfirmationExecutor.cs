namespace Hub.Business.RouteAssignments;

/// <summary>Confirma una revisión individual con contexto de negocio obtenido previamente por el servidor.</summary>
public interface IRouteAssignmentConfirmationExecutor
{
    Task<RouteConfirmationResult> ConfirmAsync(RouteConfirmationRequest request, AssignmentBusinessContext business,
        CancellationToken cancellationToken);
}
