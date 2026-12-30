using Hub.Business.Authorization;
using Hub.Business.Reports;
using Hub.Models.Enums;
using Hub.UnitTests.Authorization;
using Xunit;

namespace Hub.UnitTests.Reports;

public sealed class ReportAuthorizationTests
{
    [Theory]
    [InlineData(UserRole.SuperAdmin)]
    [InlineData(UserRole.Coordination)]
    public async Task BothActiveRolesCanReadAllAuthorizedBusinesses(UserRole role)
    {
        var fixture = new CoordinationBusinessAuthorizationTests.Fixture();
        var actor = fixture.AddAccount(role);
        var ids = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var authorization = new ReportAuthorization(fixture.Service, new BusinessBatchAuthorizationService(fixture.Service));
        Assert.Equal(ids, await authorization.AuthorizeAsync(actor.Id, ids, default));
    }

    [Fact]
    public async Task MissingActorCannotObtainBusinessesEvenWhenListIsEmpty()
    {
        var fixture = new CoordinationBusinessAuthorizationTests.Fixture();
        var authorization = new ReportAuthorization(fixture.Service, new BusinessBatchAuthorizationService(fixture.Service));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => authorization.AuthorizeAsync(Guid.Empty, [], default));
    }

    [Fact]
    public async Task ActorDeactivatedDuringBatchIsRejectedAndDenialsAreAudited()
    {
        var fixture = new CoordinationBusinessAuthorizationTests.Fixture();
        var actor = fixture.AddAccount(UserRole.Coordination);
        fixture.OnAccountLookup = count => { if (count == 2) actor.Status = UserAccountStatus.Deactivated; };
        var ids = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var authorization = new ReportAuthorization(fixture.Service, new BusinessBatchAuthorizationService(fixture.Service));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => authorization.AuthorizeAsync(actor.Id, ids, default));
        Assert.Equal(2, fixture.Events.Count);
    }

    [Fact]
    public void BusinessSpecificDenialIsOmittedFromTheAuthorizedSet()
    {
        var allowed = Guid.NewGuid(); var denied = Guid.NewGuid();
        var decisions = new[] {
            new BusinessBatchAuthorizationResult(allowed, new AuthorizationDecision(true, AuthorizationBasis.CoordinationRead, AuthorizationReasonCode.Allowed)),
            new BusinessBatchAuthorizationResult(denied, new AuthorizationDecision(false, AuthorizationBasis.Denied, AuthorizationReasonCode.NoApplicablePermission)) };
        Assert.Equal(new[] { allowed }, ReportAuthorization.SelectPermitted(decisions));
    }

    [Fact]
    public async Task AccountWithTemporaryPasswordCannotReadReport()
    {
        var fixture = new CoordinationBusinessAuthorizationTests.Fixture();
        var actor = fixture.AddAccount(UserRole.SuperAdmin);
        actor.MustChangePassword = true;
        var authorization = new ReportAuthorization(fixture.Service, new BusinessBatchAuthorizationService(fixture.Service));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => authorization.AuthorizeAsync(actor.Id, [Guid.NewGuid()], default));
        Assert.Single(fixture.Events);
    }

    [Fact]
    public async Task DeactivatedActorIsRecheckedOnNextRequest()
    {
        var fixture = new CoordinationBusinessAuthorizationTests.Fixture();
        var actor = fixture.AddAccount(UserRole.Coordination);
        var authorization = new ReportAuthorization(fixture.Service, new BusinessBatchAuthorizationService(fixture.Service));
        var ids = new[] { Guid.NewGuid() };
        Assert.Single(await authorization.AuthorizeAsync(actor.Id, ids, default));
        actor.Status = UserAccountStatus.Deactivated;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => authorization.AuthorizeAsync(actor.Id, ids, default));
    }
}
