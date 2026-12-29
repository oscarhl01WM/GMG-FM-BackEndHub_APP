using Hub.Business.Authorization;

namespace Hub.Business.RouteAssignments;

public sealed record ManualRouteLinkRequest(Guid ActorId, Guid RouteAssignmentId, Guid UnitId,
    string ExpectedVersion, Guid? ActivityAssignmentId, Guid? NewActivityId = null, string? ExpectedCatalogVersion = null);

/// <summary>Prepara el cambio manual dentro de la transacción autorizada del llamador.</summary>
public interface IManualRouteLinkRepository
{
    Task<Guid?> FindStudentIdAsync(Guid routeAssignmentId, CancellationToken cancellationToken);
    Task StageAsync(ManualRouteLinkRequest request, Guid studentId, CancellationToken cancellationToken);
}

/// <summary>Resuelve el negocio en servidor y vuelve a autorizar cada cambio de vínculo.</summary>
public sealed class ManualRouteLinkService(
    IManualRouteLinkRepository repository,
    IEnumerable<IAssignmentBusinessContextSource> businessSources,
    IRouteAssignmentMutationAuthorizer authorizer)
{
    public async Task<string> ChangeAsync(ManualRouteLinkRequest request, CancellationToken cancellationToken)
    {
        if (request is null || request.ActorId == Guid.Empty || request.RouteAssignmentId == Guid.Empty ||
            request.UnitId == Guid.Empty || request.ActivityAssignmentId == Guid.Empty || request.NewActivityId == Guid.Empty ||
            (request.ActivityAssignmentId.HasValue && request.NewActivityId.HasValue) ||
            (request.NewActivityId.HasValue != !string.IsNullOrWhiteSpace(request.ExpectedCatalogVersion)) ||
            string.IsNullOrWhiteSpace(request.ExpectedVersion)) return "invalid_input";
        var sources = businessSources.ToArray();
        if (sources.Length != 1) return "authorization_unavailable";
        var studentId = await repository.FindStudentIdAsync(request.RouteAssignmentId, cancellationToken);
        if (studentId is null) return "not_found";
        AssignmentBusinessContext? business;
        try { business = await sources[0].FindCurrentAsync(request.ActorId, studentId.Value, cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception) { return "authorization_unavailable"; }
        if (business is null || business.StudentId != studentId || business.OwnerAccountId == Guid.Empty ||
            string.IsNullOrWhiteSpace(business.Revision)) return "authorization_unavailable";
        try
        {
            var result = await authorizer.ExecuteAsync(request.ActorId, business, async token =>
            {
                await repository.StageAsync(request, studentId.Value, token);
                return "applied";
            }, cancellationToken);
            if (!result.Decision.Allowed)
                return result.DependenciesUnavailable || result.Decision.ReasonCode == AuthorizationReasonCode.BusinessStateUnavailable
                    ? "authorization_unavailable" : "permission_denied";
            return result.Value ?? "link_unavailable";
        }
        catch (RouteLinkingException error) { return error.Code; }
    }
}
