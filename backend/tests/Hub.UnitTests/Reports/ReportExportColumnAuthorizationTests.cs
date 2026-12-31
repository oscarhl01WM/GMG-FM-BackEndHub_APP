using Hub.Business.ActivityResults;
using Hub.Business.Authorization;
using Hub.Business.Reports;
using Hub.Models.Enums;
using Hub.UnitTests.Authorization;
using Xunit;

namespace Hub.UnitTests.Reports;

public sealed class ReportExportColumnAuthorizationTests
{
    [Theory]
    [InlineData(UserRole.SuperAdmin)]
    [InlineData(UserRole.Coordination)]
    public async Task AllowsExistingReportColumnsOnlyForAnAuthorizedSession(UserRole role)
    {
        var fixture = new CoordinationBusinessAuthorizationTests.Fixture();
        var actor = fixture.AddAccount(role);
        var auth = new ReportAuthorization(fixture.Service, new BusinessBatchAuthorizationService(fixture.Service));
        var service = new ReportExportColumnAuthorization(auth, new Session());
        var individual = await service.GetAllowedAsync(actor.Id, "student-route-progress", default);
        Assert.Contains("email", individual);
        var aggregate = await service.GetAllowedAsync(actor.Id, "activity-tracking", default);
        Assert.DoesNotContain("email", aggregate);
        Assert.Contains("route", aggregate);
    }
    [Fact]
    public async Task DeniesInactiveActorOrInvalidSession()
    {
        var fixture = new CoordinationBusinessAuthorizationTests.Fixture();
        var actor = fixture.AddAccount(UserRole.SuperAdmin, UserAccountStatus.Deactivated);
        var auth = new ReportAuthorization(fixture.Service, new BusinessBatchAuthorizationService(fixture.Service));
        var service = new ReportExportColumnAuthorization(auth, new Session());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.GetAllowedAsync(actor.Id, "activity-tracking", default));
        actor.Status = UserAccountStatus.Active;
        service = new ReportExportColumnAuthorization(auth, new Session { Valid = false });
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.GetAllowedAsync(actor.Id, "activity-tracking", default));
    }
    private sealed class Session : IReportSessionValidator
    {
        public bool Valid { get; init; } = true;
        public Task<bool> IsValidAsync(Guid actor, CancellationToken token) => Task.FromResult(Valid);
    }
}
