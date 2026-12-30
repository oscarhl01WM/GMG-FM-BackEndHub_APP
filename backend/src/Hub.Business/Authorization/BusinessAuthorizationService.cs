using Hub.Business.Identity;
using Hub.Business.Coverages;
using Hub.Models.Enums;
using Hub.Models.Identity;

namespace Hub.Business.Authorization;

public sealed class BusinessAuthorizationService(
    IUserAccountRepository accounts,
    ICoverageAuthorizationReader coverageReader,
    ISecurityEventSink securityEvents,
    IClock clock,
    LocalDateProvider? coverageDate = null)
{
    internal async Task<IReadOnlyList<BusinessBatchAuthorizationResult>> AuthorizeReadBatchAsync(
        IReadOnlyList<BusinessAuthorizationContext> contexts, CancellationToken cancellationToken)
    {
        if (contexts.Count == 0) return [];
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var context in contexts)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentException.ThrowIfNullOrWhiteSpace(context.TargetType);
            if (context.TargetType.Length > 80) throw new ArgumentOutOfRangeException(nameof(context));
        }
        var actorId = contexts[0].ActorAccountId;
        var actor = actorId == Guid.Empty ? null : await accounts.FindByIdAsync(actorId, cancellationToken);
        var results = new List<BusinessBatchAuthorizationResult>(contexts.Count);
        foreach (var context in contexts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var decision = await EvaluateAsync(context, actor, null, cancellationToken);
            if (!decision.Allowed)
                await securityEvents.WriteAsync(new SecurityEvent(actor?.Id, SecurityEventAction.BusinessReadDenied,
                    SecurityEventOutcome.Denied, clock.UtcNow.ToUniversalTime())
                {
                    TargetType = context.TargetType,
                    TargetId = context.BusinessId?.ToString("D"),
                    AuthorizationBasis = decision.AuthorizationBasis,
                    Reason = decision.ReasonCode.ToString(),
                    CoverageId = decision.CoverageId,
                }, cancellationToken);
            results.Add(new(context.BusinessId, decision));
        }
        return results;
    }

    public async Task<AuthorizationDecision> AuthorizeAsync(
        BusinessAuthorizationContext context,
        CancellationToken cancellationToken)
    {
        var (actor, decision) = await EvaluateContextAsync(context, cancellationToken);
        if (context.Action == ProtectedBusinessAction.Mutate || !decision.Allowed)
        {
            var action = context.Action == ProtectedBusinessAction.Read
                ? SecurityEventAction.BusinessReadDenied
                : SecurityEventAction.BusinessMutationDecision;
            var outcome = decision.Allowed ? SecurityEventOutcome.Succeeded : SecurityEventOutcome.Denied;
            await securityEvents.WriteAsync(new SecurityEvent(actor?.Id, action, outcome, clock.UtcNow.ToUniversalTime())
            {
                TargetType = context.TargetType,
                TargetId = context.BusinessId?.ToString("D"),
                AuthorizationBasis = decision.AuthorizationBasis,
                Reason = decision.ReasonCode.ToString(),
                CoverageId = decision.CoverageId,
            }, cancellationToken);
        }

        return decision;
    }

    /// <summary>Evalúa una mutación sin guardar eventos antes de la transacción del llamador.</summary>
    /// <remarks>El llamador debe registrar la decisión permitida con la mutación y las denegaciones de forma durable.</remarks>
    public async Task<AuthorizationDecision> EvaluateForTransactionAsync(
        BusinessAuthorizationContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Action != ProtectedBusinessAction.Mutate)
            throw new ArgumentException("La evaluación transaccional requiere una mutación.", nameof(context));
        var (_, decision) = await EvaluateContextAsync(context, cancellationToken);
        return decision;
    }

    /// <summary>Evalúa lectura bajo los bloqueos del llamador, sin guardar eventos anticipadamente.</summary>
    public async Task<AuthorizationDecision> EvaluateReadForTransactionAsync(
        BusinessAuthorizationContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Action != ProtectedBusinessAction.Read)
            throw new ArgumentException("La evaluación requiere una lectura.", nameof(context));
        var (_, decision) = await EvaluateContextAsync(context, cancellationToken);
        return decision;
    }

    /// <summary>Evalúa cada lectura del mismo actor bajo los bloqueos del llamador, sin auditorías anticipadas.</summary>
    public async Task<IReadOnlyList<BusinessBatchAuthorizationResult>> EvaluateReadBatchForTransactionAsync(
        IReadOnlyList<BusinessAuthorizationContext> contexts, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(contexts);
        if (contexts.Count == 0) return [];
        ArgumentNullException.ThrowIfNull(contexts[0]);
        var actorId = contexts[0].ActorAccountId;
        foreach (var context in contexts)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentException.ThrowIfNullOrWhiteSpace(context.TargetType);
            if (context.TargetType.Length > 80 || context.Action != ProtectedBusinessAction.Read ||
                context.ActorAccountId != actorId || context.OwnerAccountId is not null)
                throw new ArgumentException("El lote requiere lecturas del mismo actor sin propietario resuelto.", nameof(contexts));
        }
        var actor = actorId == Guid.Empty ? null : await accounts.FindByIdAsync(actorId, cancellationToken);
        var results = new List<BusinessBatchAuthorizationResult>(contexts.Count);
        foreach (var context in contexts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            results.Add(new(context.BusinessId, await EvaluateAsync(context, actor, null, cancellationToken)));
        }
        return results;
    }

    private async Task<(UserAccount? Actor, AuthorizationDecision Decision)> EvaluateContextAsync(
        BusinessAuthorizationContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(context.TargetType);
        if (context.TargetType.Length > 80) throw new ArgumentOutOfRangeException(nameof(context));
        if (context.Action == ProtectedBusinessAction.Mutate && context.BusinessId is null)
            throw new ArgumentException("Una mutación debe identificar el negocio.", nameof(context));

        var actor = context.ActorAccountId == Guid.Empty
            ? null
            : await accounts.FindByIdAsync(context.ActorAccountId, cancellationToken);
        UserAccount? owner = null;
        if (context.OwnerAccountId is Guid ownerId)
        {
            owner = ownerId == actor?.Id
                ? actor
                : await accounts.FindByIdAsync(ownerId, cancellationToken);
        }

        return (actor, await EvaluateAsync(context, actor, owner, cancellationToken));
    }

    private async Task<AuthorizationDecision> EvaluateAsync(
        BusinessAuthorizationContext context,
        UserAccount? actor,
        UserAccount? owner,
        CancellationToken cancellationToken)
    {
        if (actor is null)
            return Deny(AuthorizationReasonCode.AccountNotFound);
        if (!actor.CanSignIn() || actor.MustChangePassword)
            return Deny(AuthorizationReasonCode.AccountInactive);
        if (actor.Role is not (UserRole.SuperAdmin or UserRole.Coordination))
            return Deny(AuthorizationReasonCode.UnsupportedRole);

        if (context.Action == ProtectedBusinessAction.Read)
        {
            return Allow(actor.Role == UserRole.SuperAdmin
                ? AuthorizationBasis.SuperAdmin
                : AuthorizationBasis.CoordinationRead);
        }

        if (context.Action != ProtectedBusinessAction.Mutate)
            return Deny(AuthorizationReasonCode.NoApplicablePermission);
        if (context.BusinessId is null)
            return Deny(AuthorizationReasonCode.MissingBusinessId);
        if (context.BusinessState is not BusinessLifecycleState.Active)
        {
            var reason = context.BusinessState is BusinessLifecycleState.Unknown
                ? AuthorizationReasonCode.BusinessStateUnavailable
                : AuthorizationReasonCode.HistoricalBusiness;
            return Deny(reason);
        }
        if (actor.Role == UserRole.SuperAdmin)
            return Allow(AuthorizationBasis.SuperAdmin);

        if (owner is not null
            && owner.Id == actor.Id
            && owner.Role == UserRole.Coordination
            && owner.Status == UserAccountStatus.Active)
            return Allow(AuthorizationBasis.OwnPortfolio);

        if (actor.Role == UserRole.Coordination && actor.CanEditAcrossPortfolios)
            return Allow(AuthorizationBasis.CrossPortfolioPermission);

        if (owner is not null && owner.Role == UserRole.Coordination
            && context.OwnerAccountId is Guid portfolioOwnerId && owner.Id != actor.Id)
        {
            DateOnly today;
            try { today = (coverageDate ?? new LocalDateProvider(clock)).Today(); }
            catch (TimeZoneNotFoundException) { return Deny(AuthorizationReasonCode.MissingLocalDate); }
            catch (InvalidTimeZoneException) { return Deny(AuthorizationReasonCode.MissingLocalDate); }
            var match = await coverageReader.FindActiveCoverageAsync(actor.Id, portfolioOwnerId, today, cancellationToken);
            if (match is not null)
                return new AuthorizationDecision(true, AuthorizationBasis.ActiveCoverage, AuthorizationReasonCode.Allowed, match.CoverageId);
        }

        return Deny(owner is null ? AuthorizationReasonCode.OwnerNotResolved : AuthorizationReasonCode.NoApplicablePermission);
    }

    private static AuthorizationDecision Allow(AuthorizationBasis basis) =>
        new(true, basis, AuthorizationReasonCode.Allowed);

    private static AuthorizationDecision Deny(AuthorizationReasonCode reason) =>
        new(false, AuthorizationBasis.Denied, reason);
}
