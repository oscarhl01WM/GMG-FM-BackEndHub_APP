using Hub.Business.ActivityResults;
using Hub.Business.Authorization;
using Hub.Business.Reports;
using Hub.Models.Enums;
using Hub.Models.Identity;
using Hub.UnitTests.Authorization;
using Xunit;

namespace Hub.UnitTests.Reports;

public sealed class ReportExportAuthorizationTests
{
    [Fact]
    public async Task RevalidatesSessionBusinessesAndColumnsBeforeRelease()
    {
        var fixture = new CoordinationBusinessAuthorizationTests.Fixture();
        var actor = fixture.AddAccount(UserRole.Coordination);
        var session = new Session();
        var columns = new Columns();
        var authorization = new ReportAuthorization(fixture.Service, new BusinessBatchAuthorizationService(fixture.Service));
        var check = new ReportExportAuthorization(authorization, session, columns);
        var businesses = new[] { Guid.NewGuid(), Guid.NewGuid() };

        await check.RevalidateAsync(actor.Id, "student-route-progress", businesses, ["student"], default);
        Assert.Equal(2, session.Calls);
        Assert.Equal(1, columns.Calls);
        actor.Status = UserAccountStatus.Deactivated;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            check.RevalidateAsync(actor.Id, "student-route-progress", businesses, ["student"], default));
    }

    [Fact]
    public async Task RevokedSessionOrColumnPreventsRelease()
    {
        var fixture = new CoordinationBusinessAuthorizationTests.Fixture();
        var actor = fixture.AddAccount(UserRole.SuperAdmin);
        var session = new Session { Valid = false };
        var columns = new Columns();
        var authorization = new ReportAuthorization(fixture.Service, new BusinessBatchAuthorizationService(fixture.Service));
        var check = new ReportExportAuthorization(authorization, session, columns);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            check.RevalidateAsync(actor.Id, "student-route-progress", [Guid.NewGuid()], ["student"], default));
        session.Valid = true;
        columns.Allowed.Clear();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            check.RevalidateAsync(actor.Id, "student-route-progress", [Guid.NewGuid()], ["student"], default));
    }

    [Fact]
    public async Task SessionRevokedDuringBusinessCheckPreventsRelease()
    {
        var fixture = new CoordinationBusinessAuthorizationTests.Fixture();
        var actor = fixture.AddAccount(UserRole.SuperAdmin);
        var session = new Session { RevokeOnSecondCheck = true };
        var authorization = new ReportAuthorization(fixture.Service, new BusinessBatchAuthorizationService(fixture.Service));
        var check = new ReportExportAuthorization(authorization, session, new Columns());

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            check.RevalidateAsync(actor.Id, "student-route-progress", [Guid.NewGuid()], ["student"], default));
        Assert.Equal(2, session.Calls);
    }

    private sealed class Columns : IReportExportColumnAuthorization
    {
        public HashSet<string> Allowed { get; } = ["student"];
        public int Calls { get; private set; }
        public Task<IReadOnlySet<string>> GetAllowedAsync(Guid actorId, string report, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            return Task.FromResult<IReadOnlySet<string>>(Allowed.ToHashSet(StringComparer.Ordinal));
        }
    }

    private sealed class Session : IReportSessionValidator
    {
        public bool Valid { get; set; } = true;
        public bool RevokeOnSecondCheck { get; init; }
        public int Calls { get; private set; }
        public Task<bool> IsValidAsync(Guid actorId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            return Task.FromResult(Valid && !(RevokeOnSecondCheck && Calls >= 2));
        }
    }
}
