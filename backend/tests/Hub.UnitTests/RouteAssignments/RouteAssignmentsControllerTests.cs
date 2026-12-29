using System.Security.Claims;
using Hub.Api.Controllers;
using Hub.Business.RouteAssignments;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Hub.UnitTests.RouteAssignments;

public sealed class RouteAssignmentsControllerTests
{
    [Fact]
    public async Task ConfirmationUsesSessionActorAndReturnsDurableDenial()
    {
        var actor = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var fixture = new Fixture { Confirmation = new(operation, "permission_denied") };
        var controller = Controller(fixture, actor);
        controller.Request.Headers["Idempotency-Key"] = "stable-key";
        var result = Assert.IsType<ObjectResult>(await controller.Confirm(Guid.NewGuid(), new(true), default));
        Assert.Equal(403, result.StatusCode);
        Assert.Equal(actor, fixture.Request!.ActorId);
        Assert.Equal("stable-key", fixture.Request.IdempotencyKey);
        Assert.True(fixture.Request.ConfirmReplacement);
    }

    [Fact]
    public async Task ConfirmationRequiresOneKeyAndExplicitReplacementChoice()
    {
        var fixture = new Fixture();
        var controller = Controller(fixture, Guid.NewGuid());
        Assert.IsType<BadRequestObjectResult>(await controller.Confirm(Guid.NewGuid(), new(false), default));
        controller.Request.Headers["Idempotency-Key"] = "key";
        Assert.IsType<BadRequestObjectResult>(await controller.Confirm(Guid.NewGuid(), new(null), default));
        Assert.Null(fixture.Request);
    }

    [Fact]
    public async Task SuccessfulConfirmationReturnsTheOperation()
    {
        var fixture = new Fixture { Confirmation = new(Guid.NewGuid(), "applied") };
        var controller = Controller(fixture, Guid.NewGuid());
        controller.Request.Headers["Idempotency-Key"] = "key";
        Assert.IsType<OkObjectResult>(await controller.Confirm(Guid.NewGuid(), new(false), default));
    }

    [Theory]
    [InlineData("completed", 200)]
    [InlineData("processing", 202)]
    [InlineData("review_changed", 409)]
    public async Task BatchConfirmationReturnsItsDurableOperationStatus(string code, int status)
    {
        var fixture = new Fixture { Confirmation = new(Guid.NewGuid(), code) };
        var controller = Controller(fixture, Guid.NewGuid());
        controller.Request.Headers["Idempotency-Key"] = "key";
        var result = Assert.IsAssignableFrom<ObjectResult>(await controller.Confirm(Guid.NewGuid(), new(false), default));
        Assert.Equal(status, result.StatusCode);
    }

    [Theory]
    [InlineData("route_activity_hidden")]
    [InlineData("activity_configuration_invalid")]
    [InlineData("empty_route")]
    public async Task UnassignableRouteReturnsUnprocessable(string code)
    {
        var fixture = new Fixture { Confirmation = new(Guid.NewGuid(), code) };
        var controller = Controller(fixture, Guid.NewGuid());
        controller.Request.Headers["Idempotency-Key"] = "key";
        Assert.IsType<UnprocessableEntityObjectResult>(await controller.Confirm(Guid.NewGuid(), new(false), default));
    }

    [Fact]
    public async Task QueryFailsClosedAndDoesNotReturnAnotherActorsResult()
    {
        var fixture = new Fixture { Query = new("not_found") };
        var actor = Guid.NewGuid();
        var controller = Controller(fixture, actor);
        Assert.IsType<NotFoundObjectResult>(await controller.GetOperation(Guid.NewGuid(), default));
        Assert.Equal(actor, fixture.QueryActor);
        fixture.Query = new("authorization_unavailable");
        var unavailable = Assert.IsType<ObjectResult>(await controller.GetOperation(Guid.NewGuid(), default));
        Assert.Equal(503, unavailable.StatusCode);
    }

    [Fact]
    public async Task MissingActorIsUnauthorizedAndControllerRequiresSessionRoles()
    {
        var controller = Controller(new Fixture(), null);
        Assert.IsType<UnauthorizedResult>(await controller.GetOperation(Guid.NewGuid(), default));
        var attribute = Assert.Single(typeof(RouteAssignmentsController).GetCustomAttributes(typeof(AuthorizeAttribute), false));
        Assert.Contains("Coordination", ((AuthorizeAttribute)attribute).Roles);
    }

    [Fact]
    public async Task ManualOperationsRequireSessionVersionAndConfiguredService()
    {
        var anonymous = Controller(new Fixture(), null);
        Assert.IsType<UnauthorizedResult>(await anonymous.Unlink(Guid.NewGuid(), Guid.NewGuid(), default));
        var controller = Controller(new Fixture(), Guid.NewGuid());
        Assert.IsType<BadRequestObjectResult>(await controller.Unlink(Guid.NewGuid(), Guid.NewGuid(), default));
        Assert.IsType<BadRequestObjectResult>(await controller.Link(Guid.NewGuid(), Guid.NewGuid(), new(Guid.Empty, "v"), default));
        controller.Request.Headers.IfMatch = "\"version\"";
        var unavailable = Assert.IsType<ObjectResult>(await controller.Unlink(Guid.NewGuid(), Guid.NewGuid(), default));
        Assert.Equal(503, unavailable.StatusCode);
    }

    [Fact]
    public async Task CandidateQueryUsesSessionActorAndMapsChangedSetToConflict()
    {
        var actor = Guid.NewGuid();
        var fixture = new Fixture();
        var query = new CandidateQuery { Code = "candidate_set_changed" };
        var controller = Controller(fixture, actor, query);
        var route = Guid.NewGuid(); var unit = Guid.NewGuid(); var token = Guid.NewGuid();
        Assert.IsType<ConflictObjectResult>(await controller.GetLinkCandidates(route, unit, token, 2, 10, default));
        Assert.Equal(actor, query.Request!.ActorId);
        Assert.Equal(route, query.Request.RouteAssignmentId);
        Assert.Equal(token, query.Request.CandidateSetToken);
        Assert.Equal(2, query.Request.Page);
    }

    private static RouteAssignmentsController Controller(Fixture fixture, Guid? actor, IManualRouteLinkCandidatesQuery? candidates = null)
    {
        var context = new DefaultHttpContext();
        if (actor.HasValue)
            context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, actor.Value.ToString())], "test"));
        return new RouteAssignmentsController(fixture, fixture, null, candidates) { ControllerContext = new ControllerContext { HttpContext = context } };
    }

    private sealed class CandidateQuery : IManualRouteLinkCandidatesQuery
    {
        public string Code { get; init; } = "source_unavailable";
        public ManualCandidateQuery? Request { get; private set; }
        public Task<ManualCandidateQueryResult> FindAsync(ManualCandidateQuery request, CancellationToken token)
        { Request = request; return Task.FromResult(new ManualCandidateQueryResult(Code)); }
    }

    private sealed class Fixture : IRouteAssignmentConfirmationGateway, IRouteAssignmentOperationQuery
    {
        public RouteConfirmationResult Confirmation { get; init; } = new(null, "confirmation_unavailable");
        public RouteOperationQueryResult Query { get; set; } = new("authorization_unavailable");
        public RouteConfirmationRequest? Request { get; private set; }
        public Guid QueryActor { get; private set; }
        public Task<RouteConfirmationResult> ConfirmAsync(RouteConfirmationRequest request, CancellationToken token)
        { Request = request; return Task.FromResult(Confirmation); }
        public Task<RouteOperationQueryResult> FindAsync(Guid actorId, Guid operationId, CancellationToken token)
        { QueryActor = actorId; return Task.FromResult(Query); }
    }
}
