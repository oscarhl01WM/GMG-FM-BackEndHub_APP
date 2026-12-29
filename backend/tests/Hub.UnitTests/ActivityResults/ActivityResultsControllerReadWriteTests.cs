using System.Security.Claims;
using Hub.Api.Controllers;
using Hub.Business.ActivityResults;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Hub.UnitTests.ActivityResults;

public sealed class ActivityResultsControllerReadWriteTests
{
    [Fact]
    public async Task ListUsesAuthenticatedActorAndStudentWithPaging()
    {
        var actor = Guid.NewGuid(); var student = Guid.NewGuid(); var list = new FakeList();
        var controller = Controller(actor, list);
        var ok = Assert.IsType<OkObjectResult>(await controller.GetAssignments(student, 0, 50, default));
        Assert.Equal(actor, list.Actor);
        Assert.Equal(student, list.Student);
        Assert.Empty(Assert.IsType<StudentActivityAssignmentPage>(ok.Value).Items);
        Assert.IsType<UnauthorizedResult>(await Controller(null, list).GetAssignments(student, 0, 50, default));
    }

    [Theory]
    [InlineData("permission_denied", 403)]
    [InlineData("invalid_input", 400)]
    [InlineData("authorization_unavailable", 503)]
    public async Task ListMapsAuthorizationAndValidationFailures(string code, int status)
    {
        var result = Assert.IsAssignableFrom<ObjectResult>(await Controller(Guid.NewGuid(), new FakeList { Code = code })
            .GetAssignments(Guid.NewGuid(), 0, 50, default));
        Assert.Equal(status, result.StatusCode);
    }

    private static ActivityResultsController Controller(Guid? actor, FakeList list)
    {
        var identity = actor is null ? new ClaimsIdentity() : new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, actor.Value.ToString())], "test");
        return new ActivityResultsController(new FakeHistory(), list) { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) } } };
    }
    private sealed class FakeList : IStudentActivityAssignmentQuery
    {
        public string Code { get; init; } = "ok";
        public Guid Actor { get; private set; }
        public Guid Student { get; private set; }
        public Task<StudentActivityAssignmentQueryResult> FindAsync(Guid actor, Guid student, int offset, int limit, CancellationToken token)
        {
            Actor = actor; Student = student;
            return Task.FromResult(new StudentActivityAssignmentQueryResult(Code, Code == "ok" ? new([], offset, limit, false) : null));
        }
    }
    private sealed class FakeHistory : IGradeHistoryQuery
    {
        public Task<GradeHistoryQueryResult> FindAsync(Guid actor, Guid assignment, int offset, int limit, CancellationToken token) => throw new NotSupportedException();
    }
}