using System.Security.Claims;
using Hub.Api.Controllers;
using Hub.Business.Authorization;
using Hub.Business.RouteAssignments;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Hub.UnitTests.RouteAssignments;

public sealed class ActivityRetirementControllerTests
{
    [Fact]
    public async Task RetirementUsesSessionActorAndRequiresIdempotencyKey()
    {
        var source = new Fixture(); var actor = Guid.NewGuid(); var assignment = Guid.NewGuid();
        var controller = Controller(source, actor);
        Assert.IsType<BadRequestObjectResult>(await controller.Retire(assignment, new("motivo"), default));
        controller.Request.Headers["Idempotency-Key"] = "clave";
        Assert.IsType<NoContentResult>(await controller.Retire(assignment, new("motivo"), default));
        Assert.Equal(new ActivityRetirementRequest(actor, assignment, "clave", "motivo"), source.LastRequest);
    }

    [Fact]
    public async Task AssignmentListIncludesTheAuthenticatedActorForRecoveryScope()
    {
        var source = new Fixture(); var actor = Guid.NewGuid();
        var result = Assert.IsType<OkObjectResult>(await Controller(source, actor).List(Guid.NewGuid(), default));
        using var body = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(result.Value));
        Assert.Equal(actor, body.RootElement.GetProperty("actorId").GetGuid());
    }

    [Theory]
    [InlineData("assignment_already_retired")]
    [InlineData("idempotency_conflict")]
    [InlineData("send_in_progress")]
    public async Task ConflictsRemainDistinct(string code)
    {
        var source = new Fixture { Code = code };
        var controller = Controller(source, Guid.NewGuid());
        controller.Request.Headers["Idempotency-Key"] = "clave";
        var result = Assert.IsType<ConflictObjectResult>(await controller.Retire(Guid.NewGuid(), new(null), default));
        Assert.Contains(code, System.Text.Json.JsonSerializer.Serialize(result.Value));
    }

    private static ActivityAssignmentsController Controller(Fixture source, Guid actor)
    {
        var context = new DefaultHttpContext();
        context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, actor.ToString())], "test"));
        return new ActivityAssignmentsController(new ActivityAssignmentRetirementGateway(source, [source], [source]), source)
        { ControllerContext = new ControllerContext { HttpContext = context } };
    }

    private sealed class Fixture : IActivityRetirementAssignmentLookup, IAssignmentBusinessContextSource,
        IActivityRetirementExecutor, IStudentActivityAssignmentsQuery
    {
        public string Code { get; init; } = "retired";
        public Guid StudentId { get; } = Guid.NewGuid();
        public ActivityRetirementRequest? LastRequest { get; private set; }
        public Task<Guid?> FindStudentIdAsync(Guid actorId, Guid assignmentId, CancellationToken cancellationToken) => Task.FromResult<Guid?>(StudentId);
        public Task<AssignmentBusinessContext?> FindCurrentAsync(Guid actorId, Guid studentId, CancellationToken cancellationToken) =>
            Task.FromResult<AssignmentBusinessContext?>(new(StudentId, BusinessLifecycleState.Active, null, "revision"));
        public Task<ActivityRetirementResult> ExecuteAsync(ActivityRetirementRequest request, AssignmentBusinessContext business, CancellationToken cancellationToken)
        { LastRequest = request; return Task.FromResult(new ActivityRetirementResult(Code)); }
        public Task<StudentActivityAssignmentsResult> FindAsync(Guid actorId, Guid studentId, CancellationToken cancellationToken) =>
            Task.FromResult(new StudentActivityAssignmentsResult("ok", []));
    }
}
