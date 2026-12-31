using System.Security.Claims;
using Hub.Api.Controllers;
using Hub.Business.ActivityResults;
using Hub.Business.RouteAssignments;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Hub.UnitTests.ActivityResults;

public sealed class StudentHistoryControllerTests
{
    [Fact]
    public async Task RequiresSessionAndUsesActorAndStudentFromRequest()
    {
        var source = new Assignments("ok");
        var service = new StudentHistoryService(source, new Grades());
        var anonymous = Controller(service, null);
        Assert.IsType<UnauthorizedResult>(await anonymous.Get(Guid.NewGuid(), null, null, null, null, null));
        var actor = Guid.NewGuid(); var student = Guid.NewGuid();
        var ok = Assert.IsType<OkObjectResult>(await Controller(service, actor).Get(student, null, null, null, null, null));
        Assert.IsType<StudentHistoryPage>(ok.Value);
        Assert.Equal(actor, source.ActorId);
        Assert.Equal(student, source.StudentId);
    }

    [Theory]
    [InlineData("permission_denied", 403)]
    [InlineData("authorization_unavailable", 503)]
    public async Task MapsAuthorizationAndSourceFailures(string code, int status)
    {
        var controller = Controller(new StudentHistoryService(new Assignments(code), new Grades()), Guid.NewGuid());
        var result = Assert.IsAssignableFrom<ObjectResult>(await controller.Get(Guid.NewGuid(), null, null, null, null, null));
        Assert.Equal(status, result.StatusCode);
    }

    [Fact]
    public async Task ReturnsForbiddenWhenAccessIsRevokedAfterAssignmentRead()
    {
        var controller = Controller(new StudentHistoryService(new Assignments("ok"), new Grades("permission_denied")), Guid.NewGuid());
        var result = Assert.IsType<ObjectResult>(await controller.Get(Guid.NewGuid(), null, null, null, null, null));
        Assert.Equal(403, result.StatusCode);
        Assert.IsNotType<StudentHistoryPage>(result.Value);
    }

    private static StudentHistoryController Controller(StudentHistoryService service, Guid? actor)
    {
        var identity = actor is null ? new ClaimsIdentity() : new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, actor.Value.ToString())], "test");
        return new(service) { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) } } };
    }
    private sealed class Assignments(string code) : IStudentActivityAssignmentsQuery
    {
        public Guid ActorId { get; private set; }
        public Guid StudentId { get; private set; }
        public Task<StudentActivityAssignmentsResult> FindAsync(Guid actorId, Guid studentId, CancellationToken cancellationToken)
        {
            ActorId = actorId; StudentId = studentId;
            return Task.FromResult(new StudentActivityAssignmentsResult(code, [], []));
        }
    }
    private sealed class Grades(string code = "ok") : IStudentGradeRevisionsQuery
    {
        public Task<StudentGradeRevisionsResult> FindAsync(Guid actorId, Guid studentId, CancellationToken cancellationToken) => Task.FromResult(new StudentGradeRevisionsResult(code, code == "ok" ? [] : null));
    }
}
