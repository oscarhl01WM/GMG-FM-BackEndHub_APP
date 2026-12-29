using Hub.Business.Authorization;
using Hub.Models.Enums;
using Xunit;

namespace Hub.UnitTests.Authorization;

public sealed class TransactionAuthorizationTests
{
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
