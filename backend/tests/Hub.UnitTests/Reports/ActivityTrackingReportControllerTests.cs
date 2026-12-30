using System.Security.Claims;
using Hub.Api.Controllers;
using Hub.Business.Authorization;
using Hub.Business.ActivityTracking;
using Hub.Business.Reports;
using Hub.Business.Students;
using Hub.Models.Enums;
using Hub.Models.Students;
using Microsoft.AspNetCore.Authorization;
using Hub.UnitTests.Authorization;
using Hub.UnitTests.Students;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Xunit;

namespace Hub.UnitTests.Reports;

public sealed class ActivityTrackingReportControllerTests
{
    private static (ActivityTrackingReportController Controller, Guid Actor) Create(IStudentDirectoryRepository? directory = null, StudentCacheServiceTests.Store? store = null)
    {
        var fixture = new CoordinationBusinessAuthorizationTests.Fixture();
        var actor = fixture.AddAccount(UserRole.SuperAdmin);
        var service = new ActivityTrackingReportService(directory ?? new Directory(),
            new StudentCacheService(store ?? new StudentCacheServiceTests.Store(), TimeProvider.System, TimeSpan.FromHours(8), 20),
            new ReportAuthorization(fixture.Service, new BusinessBatchAuthorizationService(fixture.Service)), new Query(), new References());
        var context = new DefaultHttpContext();
        context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, actor.Id.ToString())], "test"));
        return (new ActivityTrackingReportController(service, Options.Create(new ActivityTrackingReportOptions { Enabled = true })) { ControllerContext = new ControllerContext { HttpContext = context } }, actor.Id);
    }

    [Fact]
    public async Task ReportIsDisabledByDefaultEvenForAnAuthenticatedActor()
    {
        var (original, _) = Create();
        var disabled = new ActivityTrackingReportController(null!, Options.Create(new ActivityTrackingReportOptions()))
            { ControllerContext = original.ControllerContext };
        var result = Assert.IsType<ObjectResult>(await disabled.Get(1, 25, default));
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, result.StatusCode);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(25)]
    [InlineData(50)]
    public async Task ReturnsEmptyPageWithAllowedSizes(int pageSize)
    {
        var (controller, _) = Create();
        var result = Assert.IsType<OkObjectResult>(await controller.Get(1, pageSize, default));
        var page = Assert.IsType<ReportPage>(result.Value);
        Assert.Equal(pageSize, page.PageSize);
        Assert.Empty(page.Items);
        Assert.Equal(0, page.TotalPages);
    }

    [Theory]
    [InlineData(0, 25)]
    [InlineData(1, 20)]
    public async Task InvalidPaginationReturnsBadRequest(int page, int size)
    {
        var (controller, _) = Create();
        Assert.IsType<BadRequestObjectResult>(await controller.Get(page, size, default));
    }

    [Fact]
    public async Task RejectsUnknownParameters()
    {
        var (controller, _) = Create();
        controller.Request.QueryString = new QueryString("?unknown=2026");
        Assert.IsType<BadRequestObjectResult>(await controller.Get(1, 25, default));
    }

    [Fact]
    public async Task MissingActorIsForbidden()
    {
        var (controller, _) = Create();
        controller.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity());
        Assert.IsType<ForbidResult>(await controller.Get(1, 25, default));
    }

    [Fact]
    public async Task PendingCacheReturns202WithoutCounts()
    {
        var student = new StudentReference(Guid.NewGuid(), "deal", "contact");
        var (controller, _) = Create(new OneBusiness(student));
        var response = Assert.IsType<ObjectResult>(await controller.Get(1, 25, default));
        Assert.Equal(StatusCodes.Status202Accepted, response.StatusCode);
        Assert.Equal("2", controller.Response.Headers.RetryAfter.ToString());
        var json = System.Text.Json.JsonSerializer.Serialize(response.Value);
        Assert.Contains("loading", json);
        Assert.DoesNotContain("assigned", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task FailedInitialCacheReturns503()
    {
        var student = new StudentReference(Guid.NewGuid(), "deal", "contact");
        var store = new StudentCacheServiceTests.Store();
        var now = DateTimeOffset.UtcNow;
        var failed = new StudentCacheRefreshRequest(Guid.NewGuid(), "student", student.Id.ToString("D"), now.AddMinutes(-1));
        failed.Finish(false, true, now);
        store.Work[("student", student.Id.ToString("D"))] = failed;
        var (controller, _) = Create(new OneBusiness(student), store);
        var response = Assert.IsType<ObjectResult>(await controller.Get(1, 25, default));
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task RouteAndWithoutRouteTogetherAreRejected()
    {
        var (controller, _) = Create();
        Assert.IsType<BadRequestObjectResult>(await controller.Get(1, 25, default, routeId: Guid.NewGuid(), withoutRoute: true));
    }

    [Fact]
    public void EndpointRequiresTheTwoPermittedRoles()
    {
        var attribute = Assert.Single(typeof(ActivityTrackingReportController).GetCustomAttributes(typeof(AuthorizeAttribute), false).Cast<AuthorizeAttribute>());
        Assert.Equal("SuperAdmin,Coordination", attribute.Roles);
    }

    private sealed class OneBusiness(StudentReference student) : IStudentDirectoryRepository
    {
        public Task<IReadOnlyList<StudentReference>> ListAsync(CancellationToken token) => Task.FromResult<IReadOnlyList<StudentReference>>([student]);
        public Task<StudentReference?> FindAsync(Guid id, CancellationToken token) => throw new NotSupportedException();
    }

    private sealed class Directory : IStudentDirectoryRepository
    {
        public Task<IReadOnlyList<StudentReference>> ListAsync(CancellationToken token) => Task.FromResult<IReadOnlyList<StudentReference>>([]);
        public Task<StudentReference?> FindAsync(Guid id, CancellationToken token) => throw new NotSupportedException();
    }
    private sealed class Query : IActivityTrackingReportQuery
    {
        public Task<ActivityTrackingReportSnapshot> ReadAsync(IReadOnlyList<Guid> ids, CancellationToken token) =>
            Task.FromResult(new ActivityTrackingReportSnapshot([], [], []));
    }
    private sealed class References : ICoordinationReferenceService
    {
        public string Protect(Guid actor, string owner) => "token-" + owner;
        public string? Unprotect(Guid actor, string token) => token.StartsWith("token-", StringComparison.Ordinal) ? token[6..] : null;
    }
}
