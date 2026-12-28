using System.Security.Claims;
using Hub.Api.Controllers;
using Hub.Business.Routes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Hub.UnitTests.Routes;

public sealed class RoutesDeferredEditingControllerTests
{
    [Fact]
    public void DeferredEditRequiresSession()
    {
        var controller = Create(null);
        Assert.IsType<UnauthorizedResult>(controller.DeferredEdit(Guid.NewGuid()));
    }

    [Fact]
    public void DeferredEditRejectsOtherRoles()
    {
        var controller = Create("Otro");
        Assert.IsType<ForbidResult>(controller.DeferredEdit(Guid.NewGuid()));
    }

    [Theory]
    [InlineData("SuperAdmin")]
    [InlineData("Coordination")]
    public void DeferredEditIsUnavailableForAllowedRoles(string role)
    {
        var controller = Create(role);
        var result = Assert.IsType<ObjectResult>(controller.DeferredEdit(Guid.NewGuid()));
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, result.StatusCode);
    }

    private static RoutesController Create(string? role)
    {
        var controller = new RoutesController(null!, null!, null!, null!, null!);
        var context = new DefaultHttpContext();
        if (role is not null)
            context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()), new Claim(ClaimTypes.Role, role)], "test"));
        controller.ControllerContext = new ControllerContext { HttpContext = context };
        return controller;
    }
}
