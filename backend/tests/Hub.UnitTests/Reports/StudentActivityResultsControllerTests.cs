using Hub.Api.Controllers;
using Hub.Business.Reports;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Hub.UnitTests.Reports;

public sealed class StudentActivityResultsControllerTests
{
    [Fact]
    public void ControllerRequiresBothApprovedRolesAndForbidsSharedCaching()
    {
        var type = typeof(StudentActivityResultsReportController);
        var authorization = Assert.Single(type.GetCustomAttributes(typeof(AuthorizeAttribute), true).Cast<AuthorizeAttribute>());
        Assert.Equal("SuperAdmin,Coordination", authorization.Roles);
        var cache = Assert.Single(type.GetCustomAttributes(typeof(ResponseCacheAttribute), true).Cast<ResponseCacheAttribute>());
        Assert.True(cache.NoStore);
        Assert.Equal(ResponseCacheLocation.None, cache.Location);
    }
    [Fact]
    public async Task MissingActorIsForbidden()
    {
        var controller = new StudentActivityResultsReportController(null!);
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
        Assert.IsType<ForbidResult>(await controller.Get(new StudentActivityResultsRequest(), default));
    }
}
