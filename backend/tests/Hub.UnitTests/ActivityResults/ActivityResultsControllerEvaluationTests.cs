using System.Security.Claims;
using Hub.Api.Controllers;
using Hub.Business.ActivityResults;
using Hub.Business.Authorization;
using Hub.Business.RouteAssignments;
using Hub.Models.Enums;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Hub.UnitTests.ActivityResults;

public sealed class ActivityResultsControllerEvaluationTests
{
    [Fact]
    public async Task InvalidPhoneResponseIdentifiesFieldWithoutReturningItsValue()
    {
        var fieldId = Guid.NewGuid();
        var controller = Controller(Guid.NewGuid(), new FakeQuery { Code = "invalid_phone", FieldId = fieldId }, new FakeMutation());
        var response = Assert.IsType<BadRequestObjectResult>(await controller.EvaluateResult(Guid.NewGuid(), new("none", new(null, [], []), default), default));
        var json = System.Text.Json.JsonSerializer.Serialize(response.Value);
        Assert.Contains("invalid_phone", json);
        Assert.Contains(fieldId.ToString(), json);
        Assert.DoesNotContain("uio", json);
    }
    [Fact]
    public async Task EvaluationUsesSessionActorAndDoesNotCallSave()
    {
        var actor = Guid.NewGuid(); var assignment = Guid.NewGuid(); var query = new FakeQuery { Code = "ok" };
        var mutation = new FakeMutation(); var controller = Controller(actor, query, mutation);
        var proposal = new ActivityResultProposal("none", new(null, [], []), false);
        Assert.IsType<OkObjectResult>(await controller.EvaluateResult(assignment, proposal, default));
        Assert.Equal(actor, query.Actor);
        Assert.Equal(0, mutation.Calls);
        Assert.IsType<UnauthorizedResult>(await Controller(null, query, mutation).EvaluateResult(assignment, proposal, default));
    }

    [Theory]
    [InlineData("permission_denied", 403)]
    [InlineData("result_version_conflict", 409)]
    [InlineData("invalid_input", 400)]
    [InlineData("evidence_unavailable", 503)]
    public async Task EvaluationMapsConflictDenialAndUnavailable(string code, int status)
    {
        var controller = Controller(Guid.NewGuid(), new FakeQuery { Code = code }, new FakeMutation());
        var result = Assert.IsAssignableFrom<ObjectResult>(await controller.EvaluateResult(Guid.NewGuid(), new("none", new(null, [], []), false), default));
        Assert.Equal(status, result.StatusCode);
    }

    [Fact]
    public async Task SaveUsesAuthenticatedActorAndMapsDeniedAuthorization()
    {
        var actor = Guid.NewGuid(); var mutation = new FakeMutation(); var controller = Controller(actor, new FakeQuery(), mutation);
        var response = Assert.IsType<ObjectResult>(await controller.SaveResult(Guid.NewGuid(), new("none", new(null, [], []), false), default));
        Assert.Equal(403, response.StatusCode);
        Assert.Equal(actor, mutation.Actor);
    }

    [Fact]
    public async Task ReadsCurrentValuesAndReturnsTheSavedLocalResult()
    {
        var values = new ActivityResultValues(null, [], []);
        var evaluation = new ActivityResultEvaluation("pending", [], false);
        var detail = new ActivityResultDetail(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Taller", new("attendance", null),
            new(1, [], [], []), values, evaluation, "none", true, false, null, []);
        var controller = Controller(Guid.NewGuid(), new FakeQuery { Code = "ok", Detail = detail }, new FakeMutation { Allowed = true });
        Assert.Same(detail, Assert.IsType<OkObjectResult>(await controller.GetResult(detail.AssignmentId, default)).Value);
        var saved = Assert.IsType<ActivityResultSaved>(Assert.IsType<OkObjectResult>(await controller.SaveResult(detail.AssignmentId,
            new("none", values, false), default)).Value);
        Assert.Same(values, saved.Values);
    }
    [Fact]
    public async Task QueryRejectsARevokedSessionAndMalformedVersion()
    {
        var actor = Guid.NewGuid();
        var revoked = Controller(actor, new FakeQuery { Code = "session_invalid" }, new FakeMutation());
        Assert.IsType<UnauthorizedResult>(await revoked.EvaluateResult(Guid.NewGuid(), new("none", new(null, [], []), false), default));
        var invalid = Controller(actor, new FakeQuery(), new FakeMutation());
        Assert.IsType<BadRequestObjectResult>(await invalid.EvaluateResult(Guid.NewGuid(), new("bad-version", new(null, [], []), false), default));
    }

    [Fact]
    public async Task ReadAndWriteMapMissingAssignmentAndConflictWithoutLeakingDetails()
    {
        var controller = Controller(Guid.NewGuid(), new FakeQuery { Code = "not_found" }, new FakeMutation { Error = "result_version_conflict" });
        Assert.IsType<NotFoundObjectResult>(await controller.GetResult(Guid.NewGuid(), default));
        Assert.IsType<ConflictObjectResult>(await controller.SaveResult(Guid.NewGuid(), new("none", new(null, [], []), false), default));
    }

    [Fact]
    public async Task OperationStatusUsesAuthenticatedActorAndReturnsOnlySanitizedState()
    {
        var actor = Guid.NewGuid(); var assignment = Guid.NewGuid(); var operation = Guid.NewGuid();
        var query = new FakeQuery { Operation = new(operation, "unknown", Guid.NewGuid().ToString("D"), null, true) };
        var controller = Controller(actor, query, new FakeMutation());
        var result = Assert.IsType<OkObjectResult>(await controller.GetSendOperation(assignment, operation, default));
        Assert.Equal(actor, query.Actor);
        Assert.Equal(operation, Assert.IsType<ActivitySendOperationView>(result.Value).OperationId);
        Assert.IsType<UnauthorizedResult>(await Controller(null, query, new FakeMutation()).GetSendOperation(assignment, operation, default));
    }
    private static ActivityResultsController Controller(Guid? actor, FakeQuery query, FakeMutation mutation)
    {
        var identity = actor is null ? new ClaimsIdentity() : new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, actor.Value.ToString())], "test");
        return new ActivityResultsController(new FakeHistory(), null, query, mutation) { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) } } };
    }
    private sealed class FakeQuery : IActivityResultQuery
    {
        public string Code { get; init; } = "ok";
        public ActivityResultDetail? Detail { get; init; }
        public ActivitySendOperationView? Operation { get; init; }
        public Guid? FieldId { get; init; }
        public Guid Actor { get; private set; }
        public Task<ActivityResultQueryResult> FindAsync(Guid actor, Guid assignment, CancellationToken token) => Task.FromResult(new ActivityResultQueryResult(Code, Detail));
        public Task<ActivityResultQueryResult> EvaluateAsync(Guid actor, Guid assignment, ActivityResultProposal proposal, CancellationToken token)
        { Actor = actor; return Task.FromResult(new ActivityResultQueryResult(Code, Evaluation: Code == "ok" ? new("pending", [], false) : null, FieldId: FieldId)); }
        public Task<ActivityResultQueryResult> FindSendOperationAsync(Guid actor, Guid assignment, Guid operation, CancellationToken token)
        { Actor = actor; return Task.FromResult(new ActivityResultQueryResult(Code, Operation: Operation)); }
    }
    private sealed class FakeMutation : IActivityResultMutationAuthorizer
    {
        public string? Error { get; init; }
        public bool Allowed { get; init; }
        public int Calls { get; private set; }
        public Guid Actor { get; private set; }
        public Task<RouteMutationAuthorizationResult<ActivityResultSaved>> SaveAsync(Guid actor, Guid assignment, string version, ActivityResultValues values, bool correction, CancellationToken token)
        {
            Calls++; Actor = actor;
            if (Error is not null) throw new ActivityResultWriteException(Error);
            return Task.FromResult(Allowed
                ? new RouteMutationAuthorizationResult<ActivityResultSaved>(new(true, AuthorizationBasis.OwnPortfolio, AuthorizationReasonCode.Allowed),
                    new(Guid.NewGuid(), Guid.NewGuid().ToString("D"), new("pending", [], false), values))
                : new RouteMutationAuthorizationResult<ActivityResultSaved>(new(false, AuthorizationBasis.Denied, AuthorizationReasonCode.NoApplicablePermission), null));
        }
    }
    private sealed class FakeHistory : IGradeHistoryQuery
    { public Task<GradeHistoryQueryResult> FindAsync(Guid actor, Guid assignment, int offset, int limit, CancellationToken token) => throw new NotSupportedException(); }
}
