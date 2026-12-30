using Hub.Business.Authorization;
using Hub.Models.Enums;
using Xunit;

namespace Hub.UnitTests.Authorization;

public sealed class TransactionAuthorizationTests
{
    [Fact]
    public async Task BatchReadChecksEachBusinessWithOneActorAndDefersAudit()
    {
        var fixture = new CoordinationBusinessAuthorizationTestsFixture();
        var actor = fixture.AddAccount(UserRole.Coordination);
        var contexts = Enumerable.Range(0, 3).Select(_ => new BusinessAuthorizationContext(actor.Id,
            ProtectedBusinessAction.Read, Guid.NewGuid(), BusinessLifecycleState.Unknown, null, null)).ToArray();
        var decisions = await fixture.Service.EvaluateReadBatchForTransactionAsync(contexts, default);
        Assert.Equal(contexts.Select(x => x.BusinessId), decisions.Select(x => x.BusinessId));
        Assert.All(decisions, result => Assert.True(result.Decision.Allowed));
        Assert.Empty(fixture.Events);
        await Assert.ThrowsAsync<ArgumentException>(() => fixture.Service.EvaluateReadBatchForTransactionAsync(
            [contexts[0], contexts[1] with { ActorAccountId = Guid.NewGuid() }], default));
        await Assert.ThrowsAsync<ArgumentException>(() => fixture.Service.EvaluateReadBatchForTransactionAsync(
            [contexts[0] with { Action = ProtectedBusinessAction.Mutate }], default));
        await Assert.ThrowsAsync<ArgumentException>(() => fixture.Service.EvaluateReadBatchForTransactionAsync(
            [contexts[0] with { OwnerAccountId = Guid.NewGuid() }], default));
        var missingActor = contexts.Select(context => context with { ActorAccountId = Guid.NewGuid() }).Take(1).ToArray();
        Assert.False(Assert.Single(await fixture.Service.EvaluateReadBatchForTransactionAsync(missingActor, default)).Decision.Allowed);
        Assert.Empty(await fixture.Service.EvaluateReadBatchForTransactionAsync([], default));
    }

    [Fact]
    public async Task ReadRemainsAllowedForGraduatedBusinessWithoutMutationPermission()
    {
        var fixture = new CoordinationBusinessAuthorizationTestsFixture();
        var actor = fixture.AddAccount(UserRole.Coordination);
        var context = new BusinessAuthorizationContext(actor.Id, ProtectedBusinessAction.Read,
            Guid.NewGuid(), BusinessLifecycleState.Graduated, null, null);
        Assert.True((await fixture.Service.EvaluateReadForTransactionAsync(context, CancellationToken.None)).Allowed);
        Assert.False((await fixture.Service.EvaluateForTransactionAsync(
            context with { Action = ProtectedBusinessAction.Mutate }, CancellationToken.None)).Allowed);
        Assert.Empty(fixture.Events);
    }

    [Fact]
    public async Task EvaluationDefersSuccessAuditUntilTheCallerCanCommit()
    {
        var fixture = new CoordinationBusinessAuthorizationTestsFixture();
        var actor = fixture.AddAccount(UserRole.SuperAdmin);
        var context = new BusinessAuthorizationContext(actor.Id, ProtectedBusinessAction.Mutate,
            Guid.NewGuid(), BusinessLifecycleState.Active, null, null);
        var decision = await fixture.Service.EvaluateForTransactionAsync(context, CancellationToken.None);
        Assert.True(decision.Allowed);
        Assert.Equal(AuthorizationBasis.SuperAdmin, decision.AuthorizationBasis);
        Assert.Empty(fixture.Events);
        Assert.Equal(decision, await fixture.Service.AuthorizeAsync(context, CancellationToken.None));
        Assert.Single(fixture.Events);
    }

    [Fact]
    public async Task EvaluationDoesNotInferOwnerAndLeavesDenialAuditToTheCaller()
    {
        var fixture = new CoordinationBusinessAuthorizationTestsFixture();
        var actor = fixture.AddAccount(UserRole.Coordination);
        var context = new BusinessAuthorizationContext(actor.Id, ProtectedBusinessAction.Mutate,
            Guid.NewGuid(), BusinessLifecycleState.Active, null, null);
        var decision = await fixture.Service.EvaluateForTransactionAsync(context, CancellationToken.None);
        Assert.False(decision.Allowed);
        Assert.Equal(AuthorizationReasonCode.OwnerNotResolved, decision.ReasonCode);
        Assert.Empty(fixture.Events);
        Assert.Equal(decision, await fixture.Service.AuthorizeAsync(context, CancellationToken.None));
        Assert.Single(fixture.Events);
    }

    [Fact]
    public async Task UnknownBusinessFailsClosedAndReadActionsCannotUseTheMutationEvaluator()
    {
        var fixture = new CoordinationBusinessAuthorizationTestsFixture();
        var actor = fixture.AddAccount(UserRole.SuperAdmin);
        var context = new BusinessAuthorizationContext(actor.Id, ProtectedBusinessAction.Mutate,
            Guid.NewGuid(), BusinessLifecycleState.Unknown, null, null);
        var decision = await fixture.Service.EvaluateForTransactionAsync(context, CancellationToken.None);
        Assert.False(decision.Allowed);
        Assert.Equal(AuthorizationReasonCode.BusinessStateUnavailable, decision.ReasonCode);
        Assert.Empty(fixture.Events);
        await Assert.ThrowsAsync<ArgumentException>(() => fixture.Service.EvaluateForTransactionAsync(
            context with { Action = ProtectedBusinessAction.Read }, CancellationToken.None));
    }
}
