using Hub.Business.Authorization;
using Hub.Business.RouteAssignments;
using Xunit;

namespace Hub.UnitTests.RouteAssignments;

public sealed class ActivityAssignmentRetirementGatewayTests
{
    [Fact]
    public async Task MissingExecutorFailsClosedBeforeLookingUpAssignment()
    {
        var fixture = new Fixture();
        var gateway = new ActivityAssignmentRetirementGateway(fixture, [fixture], []);
        Assert.Equal("retirement_unavailable", (await gateway.RetireAsync(fixture.Request(), default)).Code);
        Assert.False(fixture.AssignmentRead);
    }

    [Fact]
    public async Task MissingBusinessSourceFailsClosedBeforeLookingUpAssignment()
    {
        var fixture = new Fixture();
        var gateway = new ActivityAssignmentRetirementGateway(fixture, [], [fixture]);
        Assert.Equal("authorization_unavailable", (await gateway.RetireAsync(fixture.Request(), default)).Code);
        Assert.False(fixture.AssignmentRead);
    }

    [Fact]
    public async Task MultipleSourcesOrExecutorsFailClosed()
    {
        var fixture = new Fixture();
        Assert.Equal("authorization_unavailable", (await new ActivityAssignmentRetirementGateway(
            fixture, [fixture, fixture], [fixture]).RetireAsync(fixture.Request(), default)).Code);
        Assert.Equal("retirement_unavailable", (await new ActivityAssignmentRetirementGateway(
            fixture, [fixture], [fixture, fixture]).RetireAsync(fixture.Request(), default)).Code);
        Assert.False(fixture.AssignmentRead);
    }

    [Fact]
    public async Task ResolvesBusinessServerSideAndPassesCachedContextToExecutor()
    {
        var fixture = new Fixture();
        var request = fixture.Request() with { Reason = "Asignación por error" };
        var result = await fixture.Gateway().RetireAsync(request, default);
        Assert.Equal("retired", result.Code);
        Assert.Equal(request.ActorId, fixture.ContextActor);
        Assert.Equal(request.ActorId, fixture.ReadActor);
        Assert.Equal(request.AssignmentId, fixture.ReadAssignment);
        Assert.Equal(fixture.StudentId, fixture.ContextStudent);
        Assert.Equal(request, fixture.ExecutedRequest);
        Assert.Equal(fixture.StudentId, fixture.ExecutedBusiness?.StudentId);
    }

    [Fact]
    public async Task AssignmentNotFoundNeverCallsBusinessSourceOrExecutor()
    {
        var fixture = new Fixture { MissingAssignment = true };
        Assert.Equal("not_found", (await fixture.Gateway().RetireAsync(fixture.Request(), default)).Code);
        Assert.Null(fixture.ContextStudent);
        Assert.Null(fixture.ExecutedRequest);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MissingOrMismatchedCachedContextFailsClosed(bool missing)
    {
        var fixture = new Fixture { MissingBusiness = missing, MismatchedBusiness = !missing };
        Assert.Equal("authorization_unavailable", (await fixture.Gateway().RetireAsync(fixture.Request(), default)).Code);
        Assert.Null(fixture.ExecutedRequest);
    }

    [Fact]
    public async Task UnavailableSourcesAndExecutorReturnSafeFailureWithoutExposingException()
    {
        var fixture = new Fixture { ThrowFromSource = true };
        Assert.Equal("authorization_unavailable", (await fixture.Gateway().RetireAsync(fixture.Request(), default)).Code);
        Assert.Null(fixture.ExecutedRequest);
        fixture = new Fixture { ThrowFromExecutor = true };
        Assert.Equal("retirement_unavailable", (await fixture.Gateway().RetireAsync(fixture.Request(), default)).Code);
    }

    [Fact]
    public async Task InvalidRequestNeverReadsAnySource()
    {
        var fixture = new Fixture();
        var request = fixture.Request();
        foreach (var invalid in new[] { request with { ActorId = Guid.Empty }, request with { AssignmentId = Guid.Empty },
                     request with { IdempotencyKey = " " }, request with { Reason = new string('a', 501) },
                     request with { Reason = "\ud800" } })
            Assert.Equal("invalid_input", (await fixture.Gateway().RetireAsync(invalid, default)).Code);
        Assert.False(fixture.AssignmentRead);
    }

    [Fact]
    public async Task CancellationIsNotConvertedToUnavailable()
    {
        var fixture = new Fixture { CancelLookup = true };
        using var source = new CancellationTokenSource();
        source.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Gateway().RetireAsync(fixture.Request(), source.Token));
    }

    [Fact]
    public async Task HistoricalContextReachesExecutorForAuthorizedReplay()
    {
        var fixture = new Fixture { State = BusinessLifecycleState.Graduated, ResultCode = "replayed" };
        Assert.Equal("replayed", (await fixture.Gateway().RetireAsync(fixture.Request(), default)).Code);
        Assert.Equal(BusinessLifecycleState.Graduated, fixture.ExecutedBusiness?.State);
    }

    private sealed class Fixture : IActivityRetirementAssignmentLookup, IAssignmentBusinessContextSource, IActivityRetirementExecutor
    {
        public Guid StudentId { get; } = Guid.NewGuid();
        public bool MissingAssignment { get; init; }
        public bool MissingBusiness { get; init; }
        public bool MismatchedBusiness { get; init; }
        public bool ThrowFromSource { get; init; }
        public bool ThrowFromExecutor { get; init; }
        public bool CancelLookup { get; init; }
        public BusinessLifecycleState State { get; init; } = BusinessLifecycleState.Active;
        public string ResultCode { get; init; } = "retired";
        public bool AssignmentRead { get; private set; }
        public Guid? ReadAssignment { get; private set; }
        public Guid? ReadActor { get; private set; }
        public Guid? ContextActor { get; private set; }
        public Guid? ContextStudent { get; private set; }
        public ActivityRetirementRequest? ExecutedRequest { get; private set; }
        public AssignmentBusinessContext? ExecutedBusiness { get; private set; }
        public ActivityAssignmentRetirementGateway Gateway() => new(this, [this], [this]);
        public ActivityRetirementRequest Request() => new(Guid.NewGuid(), Guid.NewGuid(), "operation-key", null);
        public Task<Guid?> FindStudentIdAsync(Guid actorId, Guid assignmentId, CancellationToken token)
        {
            if (CancelLookup) token.ThrowIfCancellationRequested();
            AssignmentRead = true; ReadActor = actorId; ReadAssignment = assignmentId;
            return Task.FromResult<Guid?>(MissingAssignment ? null : StudentId);
        }
        public Task<AssignmentBusinessContext?> FindCurrentAsync(Guid actorId, Guid studentId, CancellationToken token)
        {
            if (ThrowFromSource) throw new InvalidOperationException("dato interno");
            ContextActor = actorId; ContextStudent = studentId;
            return Task.FromResult<AssignmentBusinessContext?>(MissingBusiness ? null :
                new(MismatchedBusiness ? Guid.NewGuid() : StudentId, State, null, "cache-revision"));
        }
        public Task<ActivityRetirementResult> ExecuteAsync(ActivityRetirementRequest request, AssignmentBusinessContext business,
            CancellationToken token)
        {
            if (ThrowFromExecutor) throw new InvalidOperationException("dato interno");
            ExecutedRequest = request; ExecutedBusiness = business;
            return Task.FromResult(new ActivityRetirementResult(ResultCode));
        }
    }
}
