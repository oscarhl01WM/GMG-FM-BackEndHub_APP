using System.Security.Claims;
using Hub.Api.Controllers;
using Hub.Business.RouteAssignments;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Hub.UnitTests.RouteAssignments;

public sealed class RouteAssignmentPreviewsControllerTests
{
    [Fact]
    public async Task PreviewUsesSessionActorAndRejectsHiddenActivityEvenWhenExcluded()
    {
        var fixture = new RouteAssignmentReviewServiceTests.Fixture { Hidden = true };
        var context = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, fixture.Actor.ToString())], "test")) };
        var controller = new RouteAssignmentPreviewsController(fixture.Service())
        { ControllerContext = new ControllerContext { HttpContext = context } };
        var result = await controller.Create(new(fixture.Selection, fixture.Revision, fixture.Version, [fixture.Activity]), default);
        Assert.IsType<UnprocessableEntityObjectResult>(result);
        Assert.Empty(fixture.Saved);
    }

    [Fact]
    public async Task PreviewRequiresAuthenticatedActor()
    {
        var fixture = new RouteAssignmentReviewServiceTests.Fixture();
        var controller = new RouteAssignmentPreviewsController(fixture.Service())
        { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };
        Assert.IsType<UnauthorizedResult>(await controller.Create(new(fixture.Selection, fixture.Revision, fixture.Version, []), default));
        Assert.Empty(fixture.Saved);
    }

    [Fact]
    public async Task PreviewReturnsAuthorizedBusinessAndStableHomonymPresentation()
    {
        var fixture = new RouteAssignmentReviewServiceTests.Fixture { Homonyms = true };
        var controller = Controller(fixture);
        var response = Assert.IsType<ObjectResult>(await controller.Create(
            new(fixture.Selection, fixture.Revision, fixture.Version, []), default));
        Assert.Equal(StatusCodes.Status201Created, response.StatusCode);
        var review = Assert.IsType<RouteAssignmentReviewView>(response.Value);
        Assert.NotNull(review.PreviewId);
        var business = review.Businesses.Single(x => x.StudentId == fixture.First);
        Assert.True(business.CanAssign);
        Assert.False(review.Businesses.Single(x => x.StudentId == fixture.Second).CanAssign);
        Assert.All(business.Activities, x =>
        {
            Assert.Equal("Tipo", x.TypeName);
            Assert.Equal(fixture.UtcNow, x.CatalogDate);
            Assert.StartsWith("Opción ", x.PresentationLabel);
            Assert.DoesNotContain(x.ActivityId.ToString(), x.PresentationLabel);
        });
        Assert.Equal(2, business.Activities.Select(x => x.PresentationLabel).Distinct().Count());
    }

    [Fact]
    public async Task InactiveRouteAndStaleSelectionAreRejectedWithoutSaving()
    {
        var inactive = new RouteAssignmentReviewServiceTests.Fixture { RouteInactive = true };
        Assert.IsType<ConflictObjectResult>(await Controller(inactive).Create(
            new(inactive.Selection, inactive.Revision, inactive.Version, []), default));
        Assert.Empty(inactive.Saved);
        var stale = new RouteAssignmentReviewServiceTests.Fixture();
        Assert.IsType<ConflictObjectResult>(await Controller(stale).Create(
            new(stale.Selection, Guid.NewGuid(), stale.Version, []), default));
        Assert.Empty(stale.Saved);
    }

    private static RouteAssignmentPreviewsController Controller(RouteAssignmentReviewServiceTests.Fixture fixture)
    {
        var context = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, fixture.Actor.ToString())], "test")) };
        return new RouteAssignmentPreviewsController(fixture.Service())
        { ControllerContext = new ControllerContext { HttpContext = context } };
    }
}
