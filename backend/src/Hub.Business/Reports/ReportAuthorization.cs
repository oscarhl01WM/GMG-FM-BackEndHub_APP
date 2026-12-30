using Hub.Business.Authorization;

namespace Hub.Business.Reports;

/// <summary>Revalida la cuenta y la lectura de cada negocio antes de consultar la caché.</summary>
public sealed class ReportAuthorization(BusinessAuthorizationService authorization, BusinessBatchAuthorizationService batchAuthorization)
{
    public async Task<IReadOnlyList<Guid>> AuthorizeAsync(Guid actorId, IReadOnlyList<Guid> businessIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(businessIds);
        var actor = await authorization.AuthorizeAsync(new(actorId, ProtectedBusinessAction.Read, null,
            BusinessLifecycleState.Unknown, null, null), cancellationToken);
        if (!actor.Allowed) throw new UnauthorizedAccessException();
        var ids = businessIds.Distinct().ToArray();
        if (ids.Any(id => id == Guid.Empty)) throw new ArgumentException("La identidad del negocio es obligatoria.", nameof(businessIds));
        var contexts = ids.Select(id => new BusinessAuthorizationContext(actorId, ProtectedBusinessAction.Read,
            id, BusinessLifecycleState.Unknown, null, null));
        var decisions = await batchAuthorization.AuthorizeAsync(contexts, cancellationToken);
        return SelectPermitted(decisions);
    }

    internal static IReadOnlyList<Guid> SelectPermitted(IReadOnlyList<BusinessBatchAuthorizationResult> decisions)
    {
        ArgumentNullException.ThrowIfNull(decisions);
        if (decisions.Any(item => !item.Decision.Allowed && item.Decision.ReasonCode is
                AuthorizationReasonCode.AccountNotFound or AuthorizationReasonCode.AccountInactive or AuthorizationReasonCode.UnsupportedRole))
            throw new UnauthorizedAccessException();
        return decisions.Where(item => item.Decision.Allowed && item.BusinessId is not null)
            .Select(item => item.BusinessId!.Value).ToArray();
    }
}
