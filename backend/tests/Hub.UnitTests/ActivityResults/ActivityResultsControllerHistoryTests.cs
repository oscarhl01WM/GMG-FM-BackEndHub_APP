using System.Security.Claims;
using Hub.Api.Controllers;
using Hub.Business.ActivityResults;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Hub.UnitTests.ActivityResults;

public sealed class ActivityResultsControllerHistoryTests
{
    [Fact]
    public async Task RequiresSessionAndUsesItsActorForPaginatedHistory()
    {
        var query = new FakeQuery { Result = new("ok", new([], 5, 10, false)) };
        var anonymous = Controller(query, null);
        Assert.IsType<UnauthorizedResult>(await anonymous.GetGradeHistory(Guid.NewGuid(), 5, 10, default));
        var actor = Guid.NewGuid(); var assignment = Guid.NewGuid();
        var controller = Controller(query, actor);
        var ok = Assert.IsType<OkObjectResult>(await controller.GetGradeHistory(assignment, 5, 10, default));
        Assert.Equal(actor, query.Actor);
        Assert.Equal(assignment, query.Assignment);
        Assert.Equal(5, Assert.IsType<GradeHistoryPage>(ok.Value).Offset);
    }

    [Theory]
    [InlineData("permission_denied", 403)]
    [InlineData("not_found", 404)]
    [InlineData("invalid_input", 400)]
    [InlineData("authorization_unavailable", 503)]
    public async Task MapsDenialPaginationAndDependencyErrors(string code, int status)
    {
        var controller = Controller(new FakeQuery { Result = new(code) }, Guid.NewGuid());
        var result = Assert.IsAssignableFrom<ObjectResult>(await controller.GetGradeHistory(Guid.NewGuid(), 0, 50, default));
        Assert.Equal(status, result.StatusCode);
    }

    [Fact]
    public async Task SanitizesUnexpectedErrors()
    {
        var controller = Controller(new FakeQuery { Throw = true }, Guid.NewGuid());
        var result = Assert.IsType<ObjectResult>(await controller.GetGradeHistory(Guid.NewGuid(), 0, 50, default));
        Assert.Equal(503, result.StatusCode);
        Assert.DoesNotContain("secret", System.Text.Json.JsonSerializer.Serialize(result.Value));
    }

    private static ActivityResultsController Controller(FakeQuery query, Guid? actor)
    {
        var identity = actor is null ? new ClaimsIdentity() : new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, actor.Value.ToString())], "test");
        return new ActivityResultsController(query) { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) } } };
    }

    private sealed class FakeQuery : IGradeHistoryQuery
    {
        public GradeHistoryQueryResult Result { get; init; } = new("not_found");
        public bool Throw { get; init; }
        public Guid Actor { get; private set; }
        public Guid Assignment { get; private set; }
        public Task<GradeHistoryQueryResult> FindAsync(Guid actor, Guid assignment, int offset, int limit, CancellationToken token)
        {
            Actor = actor; Assignment = assignment;
            if (Throw) throw new InvalidOperationException("secret");
            return Task.FromResult(Result);
        }
    }
}