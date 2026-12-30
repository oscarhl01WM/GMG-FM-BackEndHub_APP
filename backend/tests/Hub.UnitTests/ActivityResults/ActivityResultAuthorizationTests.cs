using Hub.Business.ActivityResults;
using Hub.Business.Authorization;
using Hub.Business.RouteAssignments;
using Hub.Models.Enums;
using Hub.Repositories.ActivityResults;
using Hub.UnitTests.Authorization;
using Xunit;

namespace Hub.UnitTests.ActivityResults;

public sealed class ActivityResultAuthorizationTests
{
    [Fact]
    public async Task UsesAssignmentBusinessAndActorFromTheServerForTheTransaction()
    {
        var actor = Guid.NewGuid(); var student = Guid.NewGuid(); var assignment = Guid.NewGuid();
        var repo = new FakeRepository { Student = student };
        var source = new FakeSource { Business = new(student, BusinessLifecycleState.Active, actor, "1") };
        var transaction = new FakeTransaction { Allowed = true };
        var service = new ActivityResultMutationAuthorizer(repo, source, transaction, new FakeSession());
        await service.SaveAsync(actor, assignment, "none", new(null, [], []), false, default);
        Assert.Equal(actor, repo.LastWrite!.ActorId);
        Assert.Equal(student, repo.LastWrite.StudentId);
        Assert.Equal(assignment, repo.LastWrite.AssignmentId);
        Assert.Equal(actor, transaction.Actor);
        Assert.Equal(student, transaction.Business!.StudentId);
    }

    [Fact]
    public async Task DenialDoesNotStageAWriteAndMismatchedContextIsRejected()
    {
        var actor = Guid.NewGuid(); var student = Guid.NewGuid(); var assignment = Guid.NewGuid();
        var repo = new FakeRepository { Student = student };
        var source = new FakeSource { Business = new(student, BusinessLifecycleState.Active, actor, "1") };
        var transaction = new FakeTransaction { Allowed = false };
        var service = new ActivityResultMutationAuthorizer(repo, source, transaction, new FakeSession());
        var denied = await service.SaveAsync(actor, assignment, "none", new(null, [], []), false, default);
        Assert.False(denied.Decision.Allowed);
        Assert.Null(repo.LastWrite);
        source.Business = source.Business with { StudentId = Guid.NewGuid() };
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SaveAsync(actor, assignment, "none", new(null, [], []), false, default));
    }

    [Fact]
    public async Task RevokedSessionPreventsStagingAndSessionIsRecheckedAfterStaging()
    {
        var actor = Guid.NewGuid(); var student = Guid.NewGuid();
        var source = new FakeSource { Business = new(student, BusinessLifecycleState.Active, actor, "1") };
        var firstRepo = new FakeRepository { Student = student };
        var service = new ActivityResultMutationAuthorizer(firstRepo, source, new FakeTransaction { Allowed = true }, new SequenceSession(false));
        var failure = await Assert.ThrowsAsync<ActivityResultWriteException>(() => service.SaveAsync(actor, Guid.NewGuid(), "none", new(null, [], []), false, default));
        Assert.Equal("session_invalid", failure.Code);
        Assert.Null(firstRepo.LastWrite);
        var secondRepo = new FakeRepository { Student = student };
        service = new ActivityResultMutationAuthorizer(secondRepo, source, new FakeTransaction { Allowed = true }, new SequenceSession(true, false));
        failure = await Assert.ThrowsAsync<ActivityResultWriteException>(() => service.SaveAsync(actor, Guid.NewGuid(), "none", new(null, [], []), false, default));
        Assert.Equal("session_invalid", failure.Code);
    }

    [Fact]
    public async Task BulkMutationAlsoRejectsARevokedSessionBeforeStaging()
    {
        var actor = Guid.NewGuid(); var student = Guid.NewGuid();
        var repo = new FakeRepository { Student = student };
        var source = new FakeSource { Business = new(student, BusinessLifecycleState.Active, actor, "1") };
        IBulkActivityResultMutationAuthorizer service = new ActivityResultMutationAuthorizer(repo, source,
            new FakeTransaction { Allowed = true }, new SequenceSession(false));
        var error = await Assert.ThrowsAsync<ActivityResultWriteException>(() => service.SaveAsync(actor, Guid.NewGuid(), "none", new(null, [], []), false, default));
        Assert.Equal("session_invalid", error.Code);
        Assert.Null(repo.LastWrite);
    }

    [Fact]
    public async Task MutationHonorsPortfolioCoverageCrossGrantAndBusinessState()
    {
        var fixture = new CoordinationBusinessAuthorizationTestsFixture();
        var admin = fixture.AddAccount(UserRole.SuperAdmin);
        var owner = fixture.AddAccount(UserRole.Coordination);
        var coordinator = fixture.AddAccount(UserRole.Coordination);
        var cross = fixture.AddAccount(UserRole.Coordination, canEditAcrossPortfolios: true);
        var student = Guid.NewGuid();
        BusinessAuthorizationContext Context(Guid actor, BusinessLifecycleState state) => new(actor, ProtectedBusinessAction.Mutate,
            student, state, owner.Id, null, "Student");
        Assert.True((await fixture.Service.EvaluateForTransactionAsync(Context(admin.Id, BusinessLifecycleState.Active), default)).Allowed);
        Assert.True((await fixture.Service.EvaluateForTransactionAsync(Context(owner.Id, BusinessLifecycleState.Active), default)).Allowed);
        Assert.False((await fixture.Service.EvaluateForTransactionAsync(Context(coordinator.Id, BusinessLifecycleState.Active), default)).Allowed);
        Assert.True((await fixture.Service.EvaluateForTransactionAsync(Context(cross.Id, BusinessLifecycleState.Active), default)).Allowed);
        fixture.CoveredDates.Add(new DateOnly(2026, 12, 22));
        Assert.True((await fixture.Service.EvaluateForTransactionAsync(Context(coordinator.Id, BusinessLifecycleState.Active), default)).Allowed);
        fixture.CoveredDates.Clear();
        Assert.False((await fixture.Service.EvaluateForTransactionAsync(Context(coordinator.Id, BusinessLifecycleState.Active), default)).Allowed);
        Assert.False((await fixture.Service.EvaluateForTransactionAsync(Context(owner.Id, BusinessLifecycleState.Graduated), default)).Allowed);
        Assert.False((await fixture.Service.EvaluateForTransactionAsync(Context(owner.Id, BusinessLifecycleState.Unknown), default)).Allowed);
        var read = new BusinessAuthorizationContext(owner.Id, ProtectedBusinessAction.Read, student, BusinessLifecycleState.Graduated, owner.Id, null, "Student");
        Assert.True((await fixture.Service.EvaluateReadForTransactionAsync(read, default)).Allowed);
    }
    private sealed class SequenceSession(params bool[] responses) : IActivityResultSessionValidator
    {
        private readonly Queue<bool> _responses = new(responses);
        public Task<bool> IsValidAsync(Guid actorId, CancellationToken token) => Task.FromResult(_responses.Dequeue());
    }
    [Fact]
    public async Task PersistenceFailureCannotBeReportedAsSuccessfulSave()
    {
        var actor = Guid.NewGuid(); var student = Guid.NewGuid();
        var repo = new FakeRepository { Student = student, Fail = true };
        var source = new FakeSource { Business = new(student, BusinessLifecycleState.Active, actor, "1") };
        var service = new ActivityResultMutationAuthorizer(repo, source, new FakeTransaction { Allowed = true }, new FakeSession());
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SaveAsync(actor, Guid.NewGuid(), "none", new(null, [], []), false, default));
    }
    private sealed class FakeSession : IActivityResultSessionValidator
    {
        public Task<bool> IsValidAsync(Guid actorId, CancellationToken token) => Task.FromResult(true);
    }
    private sealed class FakeRepository : IActivityResultRepository
    {
        public Guid? Student { get; init; }
        public bool Fail { get; init; }
        public ActivityResultWrite? LastWrite { get; private set; }
        public Task<Guid?> FindStudentIdAsync(Guid assignmentId, CancellationToken token) => Task.FromResult(Student);
        public Task<ActivityResultSaved> StageAsync(ActivityResultWrite request, CancellationToken token)
        {
            if (Fail) throw new InvalidOperationException("synthetic persistence failure");
            LastWrite = request;
            return Task.FromResult(new ActivityResultSaved(Guid.NewGuid(), Guid.NewGuid().ToString("D"), new("pending", [], false)));
        }
    }

    private sealed class FakeSource : IAssignmentBusinessContextSource
    {
        public AssignmentBusinessContext? Business { get; set; }
        public Task<AssignmentBusinessContext?> FindCurrentAsync(Guid actorId, Guid studentId, CancellationToken token) => Task.FromResult(Business);
    }

    private sealed class FakeTransaction : IRouteAssignmentMutationAuthorizer
    {
        public bool Allowed { get; init; }
        public Guid Actor { get; private set; }
        public AssignmentBusinessContext? Business { get; private set; }
        public async Task<RouteMutationAuthorizationResult<T>> ExecuteAsync<T>(Guid actorId, AssignmentBusinessContext business, Func<CancellationToken, Task<T>> work, CancellationToken token)
        {
            Actor = actorId; Business = business;
            var decision = new AuthorizationDecision(Allowed, Allowed ? AuthorizationBasis.OwnPortfolio : AuthorizationBasis.Denied,
                Allowed ? AuthorizationReasonCode.Allowed : AuthorizationReasonCode.NoApplicablePermission);
            return new(decision, Allowed ? await work(token) : default);
        }
        public Task<RouteMutationAuthorizationResult<T>> ExecuteWithDenialResultAsync<T>(Guid actorId, AssignmentBusinessContext business, RouteDenialOperationRequest request, Func<CancellationToken, Task<T>> work, CancellationToken token) => throw new NotSupportedException();
        public Task<RouteMutationAuthorizationResult<T>> ExecuteConfirmationAsync<T>(Guid actorId, AssignmentBusinessContext business, RouteDenialOperationRequest request, Func<CancellationToken, Task<RouteAuthorizedWork<T>>> work, CancellationToken token) => throw new NotSupportedException();
    }
}
