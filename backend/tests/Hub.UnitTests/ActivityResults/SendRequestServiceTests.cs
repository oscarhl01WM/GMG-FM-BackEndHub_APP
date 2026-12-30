using Hub.Business.ActivityResults;
using Hub.Business.Authorization;
using Hub.Business.RouteAssignments;
using Hub.Models.Enums;
using Hub.Repositories.ActivityResults;
using System.Text.Json;
using Xunit;

namespace Hub.UnitTests.ActivityResults;

public sealed class SendRequestServiceTests
{
    [Fact]
    public async Task UsesAuthorizedAssignmentAndPreservesOperationIdentity()
    {
        var actor = Guid.NewGuid(); var student = Guid.NewGuid(); var assignment = Guid.NewGuid(); var operation = Guid.NewGuid();
        var store = new Store(student);
        var service = new SendRequestService(store, new Source(student, actor), new Transaction(true), new Session());
        var result = await service.AcceptAsync(actor, assignment, new(operation, "saved", Guid.NewGuid().ToString("D"), null, false), default);
        Assert.True(result.Decision.Allowed);
        Assert.Equal(operation, store.Write!.Proposal.OperationId);
        Assert.Equal(student, store.Write.StudentId);
        Assert.Equal(actor, store.Write.ActorId);
        Assert.Equal(assignment, store.Write.AssignmentId);
    }

    [Fact]
    public async Task DenialDoesNotStageAnOperation()
    {
        var actor = Guid.NewGuid(); var student = Guid.NewGuid();
        var store = new Store(student);
        var service = new SendRequestService(store, new Source(student, actor), new Transaction(false), new Session());
        var result = await service.AcceptAsync(actor, Guid.NewGuid(), new(Guid.NewGuid(), "saved", Guid.NewGuid().ToString("D"), null, false), default);
        Assert.False(result.Decision.Allowed);
        Assert.Null(store.Write);
    }

    [Fact]
    public async Task SaveAndSendKeepsTheProposedValuesInOneAuthorizedOperation()
    {
        var actor = Guid.NewGuid(); var student = Guid.NewGuid(); var store = new Store(student);
        var service = new SendRequestService(store, new Source(student, actor), new Transaction(true), new Session());
        var values = new ActivityResultValues(JsonSerializer.SerializeToElement(true), [], []);
        var proposal = new ActivitySendProposal(Guid.NewGuid(), "saveAndSend", "none", values, false);
        var result = await service.AcceptAsync(actor, Guid.NewGuid(), proposal, default);
        Assert.True(result.Decision.Allowed);
        Assert.Same(values, store.Write!.Proposal.Values);
        Assert.Equal("saveAndSend", store.Write.Proposal.Mode);
    }

    [Fact]
    public async Task RejectsAmbiguousModesBeforeAuthorizingOrStaging()
    {
        var actor = Guid.NewGuid(); var student = Guid.NewGuid();
        var store = new Store(student);
        var service = new SendRequestService(store, new Source(student, actor), new Transaction(true), new Session());
        await Assert.ThrowsAsync<ActivityResultWriteException>(() => service.AcceptAsync(actor, Guid.NewGuid(),
            new(Guid.NewGuid(), "saved", "none", new(null, [], []), false), default));
        Assert.Null(store.Write);
    }

    [Fact]
    public void FingerprintBindsOperationToActorAssignmentAndRequest()
    {
        var proposal = new ActivitySendProposal(Guid.NewGuid(), "saved", Guid.NewGuid().ToString("D"), null, false);
        var request = new ActivitySendWrite(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), proposal);
        var fingerprint = ActivitySendRequestStore.Fingerprint(request);
        Assert.Equal(fingerprint, ActivitySendRequestStore.Fingerprint(request));
        Assert.NotEqual(fingerprint, ActivitySendRequestStore.Fingerprint(request with { ActorId = Guid.NewGuid() }));
        Assert.NotEqual(fingerprint, ActivitySendRequestStore.Fingerprint(request with { AssignmentId = Guid.NewGuid() }));
        Assert.NotEqual(fingerprint, ActivitySendRequestStore.Fingerprint(request with { Proposal = proposal with { Version = Guid.NewGuid().ToString("D") } }));
    }

    [Fact]
    public void ResourceKeysSeparateDealsAndNormalizePropertyNames()
    {
        Assert.Equal(ActivitySendRequestStore.ResourceKey("deal-1", "Campo"), ActivitySendRequestStore.ResourceKey("deal-1", "campo"));
        Assert.NotEqual(ActivitySendRequestStore.ResourceKey("deal-1", "campo"), ActivitySendRequestStore.ResourceKey("deal-2", "campo"));
        Assert.NotEqual(ActivitySendRequestStore.ResourceKey("1", "23"), ActivitySendRequestStore.ResourceKey("12", "3"));
    }

    [Fact]
    public void AcceptedTimesRemainOrderedEvenWhenTheClockRepeatsOrMovesBack()
    {
        var previous = new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);
        Assert.True(ActivitySendRequestStore.NextAcceptedAt(previous, previous) > previous);
        Assert.True(ActivitySendRequestStore.NextAcceptedAt(previous.AddSeconds(-1), previous) > previous);
        Assert.Equal(previous.AddSeconds(1), ActivitySendRequestStore.NextAcceptedAt(previous.AddSeconds(1), previous));
    }

    [Fact]
    public void ClientCannotSupplyTheHubSpotDealId()
    {
        var body = $$"""{"operationId":"{{Guid.NewGuid()}}","mode":"saved","version":"{{Guid.NewGuid()}}","businessCrmId":"otro"}""";
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ActivitySendProposal>(body, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }

    [Fact]
    public async Task RevokedSessionCannotBeAccepted()
    {
        var actor = Guid.NewGuid(); var student = Guid.NewGuid();
        var store = new Store(student);
        var service = new SendRequestService(store, new Source(student, actor), new Transaction(true), new RevokedSession());
        var error = await Assert.ThrowsAsync<ActivityResultWriteException>(() => service.AcceptAsync(actor, Guid.NewGuid(),
            new(Guid.NewGuid(), "saved", Guid.NewGuid().ToString("D"), null, false), default));
        Assert.Equal("session_invalid", error.Code);
        Assert.Null(store.Write);
    }

    private sealed class Store(Guid student) : IActivitySendRequestStore
    {
        public ActivitySendWrite? Write { get; private set; }
        public Task<Guid?> FindStudentIdAsync(Guid assignmentId, CancellationToken token) => Task.FromResult<Guid?>(student);
        public Task<ActivitySendAccepted> StageAsync(ActivitySendWrite request, CancellationToken token)
        { Write = request; return Task.FromResult(new ActivitySendAccepted(request.Proposal.OperationId, "queued", request.Proposal.Version)); }
    }
    private sealed class Source(Guid student, Guid actor) : IAssignmentBusinessContextSource
    {
        public Task<AssignmentBusinessContext?> FindCurrentAsync(Guid actorId, Guid studentId, CancellationToken token) =>
            Task.FromResult<AssignmentBusinessContext?>(new(student, BusinessLifecycleState.Active, actor, "revision"));
    }
    private sealed class Session : IActivityResultSessionValidator
    { public Task<bool> IsValidAsync(Guid actorId, CancellationToken token) => Task.FromResult(true); }
    private sealed class RevokedSession : IActivityResultSessionValidator
    { public Task<bool> IsValidAsync(Guid actorId, CancellationToken token) => Task.FromResult(false); }
    private sealed class Transaction(bool allowed) : IRouteAssignmentMutationAuthorizer
    {
        public async Task<RouteMutationAuthorizationResult<T>> ExecuteAsync<T>(Guid actor, AssignmentBusinessContext business, Func<CancellationToken, Task<T>> work, CancellationToken token)
        {
            var decision = new AuthorizationDecision(allowed, allowed ? AuthorizationBasis.OwnPortfolio : AuthorizationBasis.Denied,
                allowed ? AuthorizationReasonCode.Allowed : AuthorizationReasonCode.NoApplicablePermission);
            return new(decision, allowed ? await work(token) : default);
        }
        public Task<RouteMutationAuthorizationResult<T>> ExecuteWithDenialResultAsync<T>(Guid actor, AssignmentBusinessContext business, RouteDenialOperationRequest request, Func<CancellationToken, Task<T>> work, CancellationToken token) => throw new NotSupportedException();
        public Task<RouteMutationAuthorizationResult<T>> ExecuteConfirmationAsync<T>(Guid actor, AssignmentBusinessContext business, RouteDenialOperationRequest request, Func<CancellationToken, Task<RouteAuthorizedWork<T>>> work, CancellationToken token) => throw new NotSupportedException();
    }
}
