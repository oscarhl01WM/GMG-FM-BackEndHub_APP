using Hub.Business.Authorization;
using Hub.Business.Identity;
using Hub.Models.Enums;
using Hub.Models.Identity;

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

    /// <summary>Evalúa sin escribir auditoría dentro de la captura; el llamador debe registrar las denegaciones después de terminarla.</summary>
    public async Task<ReportSnapshotAuthorizationResult> EvaluateForSnapshotAsync(Guid actorId,
        IReadOnlyList<Guid> businessIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(businessIds);
        var ids = businessIds.Distinct().ToArray();
        if (ids.Any(id => id == Guid.Empty)) throw new ArgumentException("La identidad del negocio es obligatoria.", nameof(businessIds));
        var actor = await authorization.EvaluateReadForTransactionAsync(new(actorId, ProtectedBusinessAction.Read, null,
            BusinessLifecycleState.Unknown, null, null), cancellationToken);
        if (!actor.Allowed) return new(actor, []);
        var contexts = ids.Select(id => new BusinessAuthorizationContext(actorId, ProtectedBusinessAction.Read,
            id, BusinessLifecycleState.Unknown, null, null)).ToArray();
        var decisions = await authorization.EvaluateReadBatchForTransactionAsync(contexts, cancellationToken);
        return new(actor, decisions);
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

/// <summary>Resultado interno de permisos y denegaciones que deben auditarse fuera de la captura.</summary>
public sealed record ReportSnapshotAuthorizationResult(AuthorizationDecision ActorDecision,
    IReadOnlyList<BusinessBatchAuthorizationResult> Decisions)
{
    public bool ActorAllowed => ActorDecision.Allowed && !Decisions.Any(item => !item.Decision.Allowed &&
        item.Decision.ReasonCode is AuthorizationReasonCode.AccountNotFound or AuthorizationReasonCode.AccountInactive or AuthorizationReasonCode.UnsupportedRole);

    public IReadOnlyList<Guid> AllowedBusinessIds => ActorAllowed
        ? Decisions.Where(item => item.Decision.Allowed && item.BusinessId.HasValue).Select(item => item.BusinessId!.Value).ToArray()
        : [];
}

/// <summary>Registra las denegaciones tras cerrar la transacción para que sobrevivan a su reversión.</summary>
public sealed class ReportSnapshotAuditWriter(ISecurityEventSink events, IClock clock)
{
    public async Task WriteDenialsAsync(Guid actorId, ReportSnapshotAuthorizationResult result, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (!result.ActorDecision.Allowed)
        {
            await WriteAsync(actorId, null, result.ActorDecision, cancellationToken);
            return;
        }
        foreach (var item in result.Decisions.Where(item => !item.Decision.Allowed))
            await WriteAsync(actorId, item.BusinessId, item.Decision, cancellationToken);
    }

    private Task WriteAsync(Guid actorId, Guid? businessId, AuthorizationDecision decision, CancellationToken cancellationToken)
    {
        var account = actorId == Guid.Empty || decision.ReasonCode == AuthorizationReasonCode.AccountNotFound ? (Guid?)null : actorId;
        return events.WriteAsync(new SecurityEvent(account, SecurityEventAction.BusinessReadDenied,
            SecurityEventOutcome.Denied, clock.UtcNow.ToUniversalTime())
        {
            TargetType = "Business", TargetId = businessId?.ToString("D"),
            AuthorizationBasis = decision.AuthorizationBasis, Reason = decision.ReasonCode.ToString(),
            CoverageId = decision.CoverageId
        }, cancellationToken);
    }
}
