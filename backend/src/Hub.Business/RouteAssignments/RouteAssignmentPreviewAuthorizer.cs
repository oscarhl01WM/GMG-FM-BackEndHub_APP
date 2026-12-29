using Hub.Business.Authorization;
using Hub.Business.Identity;
using Hub.Models.Enums;
using Hub.Models.Identity;

namespace Hub.Business.RouteAssignments;

/// <summary>Reutiliza los permisos por negocio para revisar sin registrar un éxito de mutación.</summary>
public sealed class RouteAssignmentPreviewAuthorizer(
    BusinessAuthorizationService authorization,
    ISecurityEventSink events,
    IClock clock) : IRouteAssignmentPreviewAuthorizer
{
    public async Task<bool> CanReviewAsync(Guid actorId, AssignmentBusinessContext context, CancellationToken cancellationToken)
    {
        if (actorId == Guid.Empty || context is null || context.StudentId == Guid.Empty ||
            context.OwnerAccountId == Guid.Empty || string.IsNullOrWhiteSpace(context.Revision))
            throw new ArgumentException("El contexto de autorización es inválido.");
        var decision = await authorization.EvaluateForTransactionAsync(new BusinessAuthorizationContext(
            actorId, ProtectedBusinessAction.Mutate, context.StudentId, context.State, context.OwnerAccountId, null, "Student"),
            cancellationToken);
        if (!decision.Allowed)
        {
            await events.WriteAsync(new SecurityEvent(
                decision.ReasonCode == AuthorizationReasonCode.AccountNotFound ? null : actorId,
                SecurityEventAction.BusinessMutationDecision, SecurityEventOutcome.Denied, clock.UtcNow.ToUniversalTime())
            {
                TargetType = "Student", TargetId = context.StudentId.ToString("D"),
                AuthorizationBasis = decision.AuthorizationBasis, Reason = decision.ReasonCode.ToString()
            }, cancellationToken);
            if (context.OwnerLookupUnavailable && decision.ReasonCode == AuthorizationReasonCode.OwnerNotResolved)
                throw new RoutePreviewException("authorization_unavailable");
        }
        return decision.Allowed;
    }
}
