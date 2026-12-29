using Hub.Business.Authorization;
using Hub.Business.RouteAssignments;
using Hub.Models.Enums;
using Xunit;

namespace Hub.UnitTests.Authorization;

public sealed class RouteAssignmentPreviewAuthorizationTests
{
    [Fact]
    public async Task AllowedPreviewDoesNotRecordMutationSuccess()
    {
        var fixture = new CoordinationBusinessAuthorizationTestsFixture();
        var actor = fixture.AddAccount(UserRole.SuperAdmin);
        var authorizer = new RouteAssignmentPreviewAuthorizer(fixture.Service, fixture, fixture);
        Assert.True(await authorizer.CanReviewAsync(actor.Id,
            new AssignmentBusinessContext(Guid.NewGuid(), BusinessLifecycleState.Active, null, "revision"), default));
        Assert.Empty(fixture.Events);
    }

    [Fact]
    public async Task MissingOwnerDeniesCoordinatorAndRecordsDenial()
    {
        var fixture = new CoordinationBusinessAuthorizationTestsFixture();
        var actor = fixture.AddAccount(UserRole.Coordination);
        var authorizer = new RouteAssignmentPreviewAuthorizer(fixture.Service, fixture, fixture);
        Assert.False(await authorizer.CanReviewAsync(actor.Id,
            new AssignmentBusinessContext(Guid.NewGuid(), BusinessLifecycleState.Active, null, "revision"), default));
        var denial = Assert.Single(fixture.Events);
        Assert.Equal(SecurityEventOutcome.Denied, denial.Outcome);
        Assert.Equal(nameof(AuthorizationReasonCode.OwnerNotResolved), denial.Reason);
    }

    [Fact]
    public async Task UnknownBusinessFailsClosedEvenForSuperAdmin()
    {
        var fixture = new CoordinationBusinessAuthorizationTestsFixture();
        var actor = fixture.AddAccount(UserRole.SuperAdmin);
        var authorizer = new RouteAssignmentPreviewAuthorizer(fixture.Service, fixture, fixture);
        Assert.False(await authorizer.CanReviewAsync(actor.Id,
            new AssignmentBusinessContext(Guid.NewGuid(), BusinessLifecycleState.Unknown, null, "revision"), default));
        Assert.Equal(nameof(AuthorizationReasonCode.BusinessStateUnavailable), Assert.Single(fixture.Events).Reason);
    }

    [Fact]
    public async Task UnavailableOwnerSourceReportsUnavailabilityForPortfolioButNotSuperAdmin()
    {
        var fixture = new CoordinationBusinessAuthorizationTestsFixture();
        var coordinator = fixture.AddAccount(UserRole.Coordination);
        var admin = fixture.AddAccount(UserRole.SuperAdmin);
        var authorizer = new RouteAssignmentPreviewAuthorizer(fixture.Service, fixture, fixture);
        var business = new AssignmentBusinessContext(Guid.NewGuid(), BusinessLifecycleState.Active, null, "revision",
            OwnerLookupUnavailable: true);
        var error = await Assert.ThrowsAsync<RoutePreviewException>(() => authorizer.CanReviewAsync(coordinator.Id, business, default));
        Assert.Equal("authorization_unavailable", error.Code);
        Assert.True(await authorizer.CanReviewAsync(admin.Id, business, default));
    }
}
