using Hub.Business.Authorization;
using Hub.Business.DirectActivityAssignments;
using Hub.Business.Identity;
using Hub.Business.RouteAssignments;
using Hub.Models.Enums;
using Hub.Models.Identity;
using Hub.Repositories.Persistence;
using Hub.Repositories.RouteAssignments;

namespace Hub.Repositories.DirectActivityAssignments;

public sealed record DirectAuthorization(AssignmentBusinessContext Business, AuthorizationDecision Decision, bool ActorExists);

/// <summary>Reutiliza permisos y bloqueos de RUT-03 sin crear operaciones ni guardar anticipadamente.</summary>
public sealed class DirectActivityAssignmentMutationAuthorizer(HubDbContext db, BusinessAuthorizationService authorization,
    ITransactionalSecurityEventWriter audit, IClock clock, IDirectActivityAssignmentSessionValidator sessions)
{
    public async Task<DirectAuthorization> EvaluateAsync(Guid actorId, AssignmentBusinessContext business, CancellationToken token)
    {
        var actorExists = await SqlRouteAuthorizationLocks.AcquireAsync(db, actorId, [business], token);
        var resolved = (await SqlRouteAuthorizationLocks.RevalidateOwnersAsync(db, [business], token))[0];
        if (!await sessions.IsValidAsync(actorId, token)) throw new DirectAssignmentException("session_invalid", DirectFailureScope.Session);
        var decision = await authorization.EvaluateForTransactionAsync(new(actorId, ProtectedBusinessAction.Mutate,
            business.StudentId, business.State, resolved.OwnerAccountId, null, "Student"), token);
        if (decision.ReasonCode is AuthorizationReasonCode.AccountInactive or AuthorizationReasonCode.AccountNotFound)
            throw new DirectAssignmentException("session_invalid", DirectFailureScope.Session);
        if (decision.ReasonCode == AuthorizationReasonCode.BusinessStateUnavailable ||
            (decision.ReasonCode == AuthorizationReasonCode.OwnerNotResolved && business.OwnerLookupUnavailable))
            throw new DirectAssignmentException("source_unavailable", DirectFailureScope.Shared);
        if (decision.Allowed && resolved.OwnerAccountId != business.OwnerAccountId)
            throw new DirectAssignmentException("business_changed");
        return new(resolved, decision, actorExists);
    }

    public async Task RevalidateAsync(Guid actorId, DirectAuthorization previous, CancellationToken token)
    {
        var final = await EvaluateAsync(actorId, previous.Business, token);
        if (!final.Decision.Allowed || final.Decision.AuthorizationBasis != previous.Decision.AuthorizationBasis ||
            final.Decision.CoverageId != previous.Decision.CoverageId)
            throw new DirectAssignmentException("permission_denied");
    }

    public void StageDecision(Guid actorId, DirectAuthorization context)
    {
        audit.Stage(new SecurityEvent(context.ActorExists ? actorId : null, SecurityEventAction.BusinessMutationDecision,
            context.Decision.Allowed ? SecurityEventOutcome.Succeeded : SecurityEventOutcome.Denied, clock.UtcNow.ToUniversalTime())
        {
            TargetType = "Student", TargetId = context.Business.StudentId.ToString("D"),
            AuthorizationBasis = context.Decision.AuthorizationBasis, Reason = context.Decision.ReasonCode.ToString(),
            CoverageId = context.Decision.Allowed ? context.Decision.CoverageId : null
        });
    }
    public static string DenialCode(AuthorizationDecision decision) =>
        decision.ReasonCode == AuthorizationReasonCode.HistoricalBusiness ? "business_ineligible" : "permission_denied";
}
