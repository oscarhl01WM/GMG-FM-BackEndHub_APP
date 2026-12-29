using Hub.Business.Authorization;

namespace Hub.Business.RouteAssignments;

/// <summary>Atiende denegaciones individuales mientras la confirmación completa permanece diferida.</summary>
public interface IRouteAssignmentConfirmationGateway
{
    Task<RouteConfirmationResult> ConfirmAsync(RouteConfirmationRequest request, CancellationToken cancellationToken);
}

public sealed class RouteAssignmentConfirmationGateway(
    IRoutePreviewRepository previews,
    IEnumerable<IAssignmentBusinessContextSource> businessSources,
    IRouteAssignmentMutationAuthorizer authorization,
    IEnumerable<IRouteAssignmentConfirmationExecutor>? executors = null,
    BatchRouteAssignmentService? batch = null) : IRouteAssignmentConfirmationGateway
{
    public async Task<RouteConfirmationResult> ConfirmAsync(RouteConfirmationRequest request, CancellationToken cancellationToken)
    {
        if (request is null || request.ActorId == Guid.Empty || request.PreviewId == Guid.Empty ||
            string.IsNullOrWhiteSpace(request.IdempotencyKey)) return new(null, "invalid_input");
        var sources = businessSources.ToArray();
        if (sources.Length != 1) return new(null, "authorization_unavailable");
        var preview = await previews.FindAsync(request.PreviewId, request.ActorId, cancellationToken);
        if (preview is null) return new(null, "review_unavailable");
        if (preview.Businesses.Count != 1 || (preview.Omissions?.Count ?? 0) > 0)
        {
            if (batch is null) return new(null, "batch_unavailable");
            var result = await batch.ConfirmAsync(new(request.ActorId, request.PreviewId,
                request.IdempotencyKey, request.ConfirmReplacement), cancellationToken);
            return new(result.OperationId, result.Code);
        }
        var studentId = preview.Businesses[0].StudentId;
        AssignmentBusinessContext? business;
        try { business = await sources[0].FindCurrentAsync(request.ActorId, studentId, cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception) { return new(null, "authorization_unavailable"); }
        if (business is null || business.StudentId != studentId || business.OwnerAccountId == Guid.Empty ||
            string.IsNullOrWhiteSpace(business.Revision)) return new(null, "authorization_unavailable");

        var availableExecutors = executors?.ToArray() ?? [];
        if (availableExecutors.Length > 1) return new(null, "confirmation_unavailable");
        if (availableExecutors.Length == 1)
            return await availableExecutors[0].ConfirmAsync(request, business, cancellationToken);

        try
        {
            var result = await authorization.ExecuteWithDenialResultAsync<RouteConfirmationResult>(request.ActorId, business,
                new RouteDenialOperationRequest(request.PreviewId, request.IdempotencyKey, request.ConfirmReplacement),
                _ => throw new ConfirmationUnavailableException(), cancellationToken);
            var code = result.DependenciesUnavailable || result.Decision.ReasonCode == AuthorizationReasonCode.BusinessStateUnavailable
                ? "authorization_unavailable" : "permission_denied";
            return new(result.DenialOperationId, code);
        }
        catch (ConfirmationUnavailableException) { return new(null, "confirmation_unavailable"); }
    }

    // RUT-02 y el protocolo de catálogo deben estar completos y validados antes de aplicar una ruta.
    private sealed class ConfirmationUnavailableException : Exception { }
}
