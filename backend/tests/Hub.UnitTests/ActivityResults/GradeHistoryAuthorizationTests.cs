using Hub.Business.ActivityResults;
using Hub.Business.Authorization;
using Hub.Business.RouteAssignments;
using Hub.Models.Enums;
using Hub.UnitTests.Authorization;
using Xunit;

namespace Hub.UnitTests.ActivityResults;

public sealed class GradeHistoryAuthorizationTests
{
    [Fact]
    public async Task AllowsSuperAdminAndOwnPortfolioButDeniesUnknownOrInactiveActor()
    {
        var fixture = new CoordinationBusinessAuthorizationTestsFixture();
        var admin = fixture.AddAccount(UserRole.SuperAdmin);
        var owner = fixture.AddAccount(UserRole.Coordination);
        var inactive = fixture.AddAccount(UserRole.Coordination, UserAccountStatus.Deactivated);
        var service = new GradeHistoryAuthorization(fixture, fixture, fixture);
        var business = new AssignmentBusinessContext(Guid.NewGuid(), BusinessLifecycleState.Active, owner.Id, "1");
        Assert.True(await service.CanReadAsync(admin.Id, business, default));
        Assert.True(await service.CanReadAsync(owner.Id, business, default));
        Assert.False(await service.CanReadAsync(inactive.Id, business, default));
        Assert.False(await service.CanReadAsync(Guid.NewGuid(), business, default));
        Assert.False(await service.CanReadAsync(owner.Id, business with { OwnerAccountId = null }, default));
        Assert.False(await service.CanReadAsync(owner.Id, business with { OwnerLookupUnavailable = true }, default));
        Assert.False(await service.CanReadAsync(owner.Id, business with { State = BusinessLifecycleState.Unknown }, default));
    }

    [Fact]
    public async Task CrossPortfolioGrantDoesNotReplaceCurrentCoverageAndRevocationIsRechecked()
    {
        var fixture = new CoordinationBusinessAuthorizationTestsFixture();
        var owner = fixture.AddAccount(UserRole.Coordination);
        var coordinator = fixture.AddAccount(UserRole.Coordination, canEditAcrossPortfolios: true);
        var service = new GradeHistoryAuthorization(fixture, fixture, fixture);
        var business = new AssignmentBusinessContext(Guid.NewGuid(), BusinessLifecycleState.Active, owner.Id, "1");
        Assert.False(await service.CanReadAsync(coordinator.Id, business, default));
        fixture.CoveredDates.Add(new DateOnly(2026, 12, 21));
        Assert.False(await service.CanReadAsync(coordinator.Id, business, default));
        fixture.CoveredDates.Add(new DateOnly(2026, 12, 22));
        Assert.True(await service.CanReadAsync(coordinator.Id, business, default));
        fixture.CoveredDates.Clear();
        Assert.False(await service.CanReadAsync(coordinator.Id, business, default));
    }
}