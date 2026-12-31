using Hub.Business.Authorization;
using Hub.Business.Reports;
using Hub.Models.Enums;
using Hub.UnitTests.Authorization;
using Xunit;

namespace Hub.UnitTests.Reports;

public sealed class ReportSnapshotAuthorizationTests
{
    [Fact]
    public async Task TransactionalEvaluationDefersAuditAndKeepsAuthorizedBusinesses()
    {
        var fixture = new CoordinationBusinessAuthorizationTests.Fixture();
        var actor = fixture.AddAccount(UserRole.Coordination);
        var source = new ReportAuthorization(fixture.Service, new BusinessBatchAuthorizationService(fixture.Service));
        var ids = new[] { Guid.NewGuid(), Guid.NewGuid() };

        var decision = await source.EvaluateForSnapshotAsync(actor.Id, ids, default);
        Assert.True(decision.ActorAllowed);
        Assert.Equal(ids, decision.AllowedBusinessIds);
        Assert.Empty(fixture.Events);
    }

    [Fact]
    public async Task RejectedActorCanBeAuditedAfterCaptureHasEnded()
    {
        var fixture = new CoordinationBusinessAuthorizationTests.Fixture();
        var actor = fixture.AddAccount(UserRole.Coordination, UserAccountStatus.Deactivated);
        var source = new ReportAuthorization(fixture.Service, new BusinessBatchAuthorizationService(fixture.Service));

        var decision = await source.EvaluateForSnapshotAsync(actor.Id, [Guid.NewGuid()], default);
        Assert.False(decision.ActorAllowed);
        Assert.Empty(fixture.Events);
        await new ReportSnapshotAuditWriter(fixture, fixture).WriteDenialsAsync(actor.Id, decision, default);
        var audit = Assert.Single(fixture.Events);
        Assert.Equal(SecurityEventAction.BusinessReadDenied, audit.Action);
        Assert.Equal(AuthorizationReasonCode.AccountInactive.ToString(), audit.Reason);
    }

    [Fact]
    public async Task DeferredAuditIncludesOnlyDeniedBusinessDecisions()
    {
        var fixture = new CoordinationBusinessAuthorizationTests.Fixture();
        var actor = fixture.AddAccount(UserRole.SuperAdmin);
        var denied = Guid.NewGuid();
        var allowed = Guid.NewGuid();
        var result = new ReportSnapshotAuthorizationResult(
            new AuthorizationDecision(true, AuthorizationBasis.SuperAdmin, AuthorizationReasonCode.Allowed),
            [
                new BusinessBatchAuthorizationResult(allowed, new AuthorizationDecision(true, AuthorizationBasis.SuperAdmin, AuthorizationReasonCode.Allowed)),
                new BusinessBatchAuthorizationResult(denied, new AuthorizationDecision(false, AuthorizationBasis.Denied, AuthorizationReasonCode.NoApplicablePermission))
            ]);

        await new ReportSnapshotAuditWriter(fixture, fixture).WriteDenialsAsync(actor.Id, result, default);
        var audit = Assert.Single(fixture.Events);
        Assert.Equal(denied.ToString("D"), audit.TargetId);
        Assert.Equal(AuthorizationReasonCode.NoApplicablePermission.ToString(), audit.Reason);
    }
}
