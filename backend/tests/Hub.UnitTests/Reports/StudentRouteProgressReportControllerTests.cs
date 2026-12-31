using System.Security.Claims;
using Hub.Api.Controllers;
using Hub.Business.ActivityTracking;
using Hub.Business.Authorization;
using Hub.Business.RouteAssignments;
using Hub.Business.Students;
using Hub.Models.Enums;
using Hub.Models.Students;
using Hub.UnitTests.Authorization;
using Hub.UnitTests.Students;
using Hub.Business.Reports;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Hub.UnitTests.Reports;

public sealed class StudentRouteProgressReportControllerTests
{
    [Fact]
    public void ControllerRequiresApprovedRolesAndForbidsSharedCaching()
    {
        var type = typeof(StudentRouteProgressReportController);
        var authorization = Assert.Single(type.GetCustomAttributes(typeof(AuthorizeAttribute), true).Cast<AuthorizeAttribute>());
        Assert.Equal("SuperAdmin,Coordination", authorization.Roles);
        Assert.True(Assert.Single(type.GetCustomAttributes(typeof(ResponseCacheAttribute), true).Cast<ResponseCacheAttribute>()).NoStore);
    }

    [Fact]
    public async Task MissingActorIsForbidden()
    {
        var controller = new StudentRouteProgressReportController(null!) {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        Assert.IsType<ForbidResult>(await controller.Get(new StudentRouteProgressRequest(), default));
    }
    [Fact]
    public async Task QueryIsAvailableWithoutFeatureConfiguration()
    {
        var controller = Create([]);
        var result = Assert.IsType<OkObjectResult>(await controller.Get(new(), default));
        Assert.Empty(Assert.IsType<StudentRouteProgressPage>(result.Value).Items);
    }

    [Fact]
    public async Task InitialLoadingReturns202()
    {
        var controller = Create([new StudentReference(Guid.NewGuid(), "deal", "contact")]);
        var result = Assert.IsType<ObjectResult>(await controller.Get(new(), default));
        Assert.Equal(StatusCodes.Status202Accepted, result.StatusCode);
        Assert.Equal("2", controller.Response.Headers.RetryAfter.ToString());
    }

    [Fact]
    public async Task FailedCacheReturns503()
    {
        var business = new StudentReference(Guid.NewGuid(), "deal", "contact");
        var store = new StudentCacheServiceTests.Store();
        var now = DateTimeOffset.UtcNow;
        var failed = new StudentCacheRefreshRequest(Guid.NewGuid(), "student", business.Id.ToString("D"), now.AddMinutes(-1));
        failed.Finish(false, true, now);
        store.Work[("student", business.Id.ToString("D"))] = failed;
        var controller = Create([business], store);
        var result = Assert.IsType<ObjectResult>(await controller.Get(new(), default));
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, result.StatusCode);
    }

    private static StudentRouteProgressReportController Create(IReadOnlyList<StudentReference> businesses, StudentCacheServiceTests.Store? store = null)
    {
        var fixture = new CoordinationBusinessAuthorizationTests.Fixture();
        var actor = fixture.AddAccount(UserRole.SuperAdmin);
        var service = new StudentRouteProgressReportService(new Directory(businesses),
            new StudentCacheService(store ?? new StudentCacheServiceTests.Store(), TimeProvider.System, TimeSpan.FromHours(8), 100),
            new ReportAuthorization(fixture.Service, new BusinessBatchAuthorizationService(fixture.Service)),
            new Progress(), new References(), "pipeline");
        var context = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, actor.Id.ToString())], "test")) };
        return new(service) { ControllerContext = new ControllerContext { HttpContext = context } };
    }
    private sealed class Directory(IReadOnlyList<StudentReference> values) : IStudentDirectoryRepository
    {
        public Task<IReadOnlyList<StudentReference>> ListAsync(CancellationToken token) => Task.FromResult(values);
        public Task<StudentReference?> FindAsync(Guid id, CancellationToken token) => throw new NotSupportedException();
    }
    private sealed class Progress : IRouteProgressSource
    {
        public Task<IReadOnlyDictionary<Guid, RouteProgressSummary>> ReadAsync(Guid actor, IReadOnlyCollection<Guid> ids, CancellationToken token)
            => Task.FromResult<IReadOnlyDictionary<Guid, RouteProgressSummary>>(new Dictionary<Guid, RouteProgressSummary>());
    }
    private sealed class References : ICoordinationReferenceService
    {
        public string Protect(Guid actor, string owner) => owner;
        public string? Unprotect(Guid actor, string token) => token;
    }
}
