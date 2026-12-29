using System.Security.Claims;
using System.Text.Json;
using Hub.Api.Controllers;
using Hub.Business.RouteAssignments;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Hub.UnitTests.RouteAssignments;

public sealed class RouteAssignmentSelectionsControllerTests
{
    [Fact]
    public async Task MissingBusinessSourceFailsClosedForSelectionAndDirectory()
    {
        var controller = Controller(Guid.NewGuid());
        foreach (var result in new[] { await controller.Create(new([]), default), await controller.Get(Guid.NewGuid(), default),
            await controller.Update(Guid.NewGuid(), new(Guid.NewGuid(), "select", [], null), default),
            await controller.Candidates(null, null, null, 1, default) })
        {
            var response = Assert.IsType<ObjectResult>(result);
            Assert.Equal(503, response.StatusCode);
            using var body = JsonDocument.Parse(JsonSerializer.Serialize(response.Value));
            Assert.Equal("assignment_source_not_configured", body.RootElement.GetProperty("code").GetString());
        }
    }

    [Fact]
    public async Task MultipleBusinessSourcesAreReportedAsUnavailableRatherThanDisabled()
    {
        var controller = Controller(Guid.NewGuid(), [new Source(), new Source()]);
        var response = Assert.IsType<ObjectResult>(await controller.Create(new([]), default));
        Assert.Equal(503, response.StatusCode);
        using var body = JsonDocument.Parse(JsonSerializer.Serialize(response.Value));
        Assert.Equal("selection_source_unavailable", body.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task MissingActorIsRejectedBeforeCallingSources()
    {
        var controller = Controller(null);
        Assert.IsType<UnauthorizedResult>(await controller.Create(new([]), default));
        Assert.IsType<UnauthorizedResult>(await controller.Candidates(null, null, null, 1, default));
    }

    private static RouteAssignmentSelectionsController Controller(Guid? actor, IEnumerable<IAssignmentBusinessContextSource>? sources = null)
    {
        var context = new DefaultHttpContext();
        if (actor.HasValue) context.User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, actor.Value.ToString())], "test"));
        return new RouteAssignmentSelectionsController(null!, null!, sources ?? [], null!)
        { ControllerContext = new ControllerContext { HttpContext = context } };
    }

    private sealed class Source : IAssignmentBusinessContextSource
    {
        public Task<AssignmentBusinessContext?> FindCurrentAsync(Guid actor, Guid student, CancellationToken token) =>
            throw new InvalidOperationException("No debe consultar una fuente ambigua.");
    }
}
