using Hub.Business.Authorization;
using Hub.Business.RouteAssignments;
using Hub.Models.Enums;
using Xunit;

namespace Hub.UnitTests.RouteAssignments;

public sealed class RouteAssignmentConfirmationGatewayTests
{
    [Fact]
    public async Task MissingBusinessSourceFailsClosed()
    {
        var fixture = new Fixture();
        var gateway = new RouteAssignmentConfirmationGateway(fixture, [], fixture);
        var result = await gateway.ConfirmAsync(fixture.Request(), default);
        Assert.Equal("authorization_unavailable", result.Code);
        Assert.False(fixture.PreviewRead);
    }

    [Fact]
    public async Task AnotherActorCannotConfirmThePreview()
    {
        var fixture = new Fixture();
        var result = await fixture.Gateway().ConfirmAsync(fixture.Request() with { ActorId = Guid.NewGuid() }, default);
        Assert.Equal("review_unavailable", result.Code);
        Assert.False(fixture.AuthorizationCalled);
    }

    [Fact]
    public async Task DenialReturnsTheDurableOperationWithoutApplying()
    {
        var fixture = new Fixture();
        var result = await fixture.Gateway().ConfirmAsync(fixture.Request(), default);
        Assert.Equal("permission_denied", result.Code);
        Assert.Equal(fixture.DenialOperationId, result.OperationId);
        Assert.True(fixture.AuthorizationCalled);
    }

    [Fact]
    public async Task AuthorizedRequestRemainsUnavailableUntilTheFullProtocolExists()
    {
        var fixture = new Fixture { Allowed = true };
        var result = await fixture.Gateway().ConfirmAsync(fixture.Request(), default);
        Assert.Equal("confirmation_unavailable", result.Code);
        Assert.Null(result.OperationId);
    }

    [Fact]
    public async Task AvailableExecutorReceivesServerResolvedBusiness()
    {
        var fixture = new Fixture();
        var executor = new Executor();
        var gateway = new RouteAssignmentConfirmationGateway(fixture, [fixture], fixture, [executor]);
        var result = await gateway.ConfirmAsync(fixture.Request(), default);
        Assert.Equal("applied", result.Code);
        Assert.Equal(fixture.Request().ActorId, executor.ActorId);
        Assert.NotEqual(Guid.Empty, executor.StudentId);
    }

    [Fact]
    public async Task InvalidatedPreviewStillReachesExecutorToRecoverExistingResult()
    {
        var fixture = new Fixture { PreviewInvalidated = true };
        var executor = new Executor();
        var gateway = new RouteAssignmentConfirmationGateway(fixture, [fixture], fixture, [executor]);
        Assert.Equal("applied", (await gateway.ConfirmAsync(fixture.Request(), default)).Code);
        Assert.Equal(fixture.Request().ActorId, executor.ActorId);
    }

    private sealed class Executor : IRouteAssignmentConfirmationExecutor
    {
        public Guid ActorId { get; private set; }
        public Guid StudentId { get; private set; }
        public Task<RouteConfirmationResult> ConfirmAsync(RouteConfirmationRequest request, AssignmentBusinessContext business,
            CancellationToken token)
        {
            ActorId = request.ActorId;
            StudentId = business.StudentId;
            return Task.FromResult(new RouteConfirmationResult(Guid.NewGuid(), "applied"));
        }
    }

    private sealed class Fixture : IRoutePreviewRepository, IAssignmentBusinessContextSource, IRouteAssignmentMutationAuthorizer
    {
        private readonly Guid actor = Guid.NewGuid(), preview = Guid.NewGuid(), student = Guid.NewGuid(), version = Guid.NewGuid();
        public Guid DenialOperationId { get; } = Guid.NewGuid();
        public bool Allowed { get; init; }
        public bool PreviewInvalidated { get; init; }
        public bool PreviewRead { get; private set; }
        public bool AuthorizationCalled { get; private set; }
        public RouteConfirmationRequest Request() => new(actor, preview, "key", false);
        public RouteAssignmentConfirmationGateway Gateway() => new(this, [this], this);
        public Task<StoredRoutePreview?> FindAsync(Guid id, Guid actorId, CancellationToken token)
        {
            PreviewRead = true;
            if (id != preview || actorId != actor) return Task.FromResult<StoredRoutePreview?>(null);
            var draft = new RoutePreviewDraft(actor, student, version, "route", "business", "assignments",
                new Dictionary<Guid, string>(), new RouteMatchResult(
                    [new(RouteUnitKind.Requirement, Guid.NewGuid(), 1, null, null, RouteUnitDisposition.Pending)],
                    new Dictionary<Guid, string>()), []);
            return Task.FromResult<StoredRoutePreview?>(new(preview, actor, version, PreviewInvalidated, [draft]));
        }
        public Task<AssignmentBusinessContext?> FindCurrentAsync(Guid actorId, Guid studentId, CancellationToken token) =>
            Task.FromResult<AssignmentBusinessContext?>(new(studentId, BusinessLifecycleState.Active, null, "revision"));
        public async Task<RouteMutationAuthorizationResult<T>> ExecuteWithDenialResultAsync<T>(Guid actorId,
            AssignmentBusinessContext business, RouteDenialOperationRequest request,
            Func<CancellationToken, Task<T>> mutation, CancellationToken token)
        {
            AuthorizationCalled = true;
            if (Allowed) return new(new(true, AuthorizationBasis.SuperAdmin, AuthorizationReasonCode.Allowed), await mutation(token));
            return new RouteMutationAuthorizationResult<T>(new(false, AuthorizationBasis.Denied, AuthorizationReasonCode.OwnerNotResolved), default)
                { DenialOperationId = DenialOperationId };
        }
        public Task<RouteMutationAuthorizationResult<T>> ExecuteAsync<T>(Guid actorId, AssignmentBusinessContext business,
            Func<CancellationToken, Task<T>> mutation, CancellationToken token) => throw new NotSupportedException();
        public Task<RouteMutationAuthorizationResult<T>> ExecuteConfirmationAsync<T>(Guid actorId, AssignmentBusinessContext business,
            RouteDenialOperationRequest request, Func<CancellationToken, Task<RouteAuthorizedWork<T>>> work,
            CancellationToken token) => throw new NotSupportedException();
        public Task CreateAsync(Guid id, Guid actorId, IReadOnlyCollection<RoutePreviewDraft> drafts, DateTimeOffset date, CancellationToken token) => throw new NotSupportedException();
        public Task<StoredRoutePreview?> FindForUpdateAsync(Guid id, Guid actorId, CancellationToken token) => throw new NotSupportedException();
        public Task<bool> InvalidateAsync(Guid id, Guid actorId, CancellationToken token) => throw new NotSupportedException();
    }
}
