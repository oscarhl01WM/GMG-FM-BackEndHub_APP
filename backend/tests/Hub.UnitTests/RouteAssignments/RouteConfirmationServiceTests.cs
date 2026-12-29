using Hub.Business.RouteAssignments;
using Hub.Models.RouteAssignments;
using Xunit;

namespace Hub.UnitTests.RouteAssignments;

public sealed class RouteConfirmationServiceTests
{
    private static readonly Guid Actor = Guid.NewGuid();
    private static readonly Guid Student = Guid.NewGuid();
    private static readonly Guid Preview = Guid.NewGuid();
    private static readonly Guid Version = Guid.NewGuid();
    private static readonly Guid Activity = Guid.NewGuid();
    private static readonly RoutePreviewDraft Draft = new(Actor, Student, Version, "route", "business", "assignments",
        new Dictionary<Guid, string> { [Activity] = "catalog" },
        new RouteMatchResult([new(RouteUnitKind.Activity, Guid.NewGuid(), 1, Activity, null, RouteUnitDisposition.Create)],
            new Dictionary<Guid, string>()), []);

    [Fact]
    public async Task CommitsAssignmentOutcomeAndAuditTogetherAndReplaysTheSameResult()
    {
        var store = new SyntheticStore();
        var service = Create(store);
        var first = await service.ConfirmAsync(Request(), CancellationToken.None);
        var replay = await service.ConfirmAsync(Request(), CancellationToken.None);
        Assert.Equal("applied", first.Code);
        Assert.Equal(first, replay);
        Assert.Equal(1, store.CommittedAssignments);
        Assert.Equal(1, store.SuccessAudits);
        Assert.Equal(RouteAssignmentOperationStatus.Completed, store.Operation!.Status);
    }

    [Fact]
    public async Task ReusingTheKeyForDifferentRequestIsAConflict()
    {
        var store = new SyntheticStore();
        var service = Create(store);
        await service.ConfirmAsync(Request(), CancellationToken.None);
        var result = await service.ConfirmAsync(Request() with { ConfirmReplacement = true }, CancellationToken.None);
        Assert.Equal("idempotency_conflict", result.Code);
        Assert.Equal(1, store.CommittedAssignments);
    }

    [Fact]
    public async Task ReplayRequiresCurrentPermissionToReadTheOperation()
    {
        var store = new SyntheticStore();
        var service = Create(store);
        await service.ConfirmAsync(Request(), CancellationToken.None);
        store.CanRead = false;
        var result = await service.ConfirmAsync(Request(), CancellationToken.None);
        Assert.Equal("permission_denied", result.Code);
        Assert.Null(result.OperationId);
        Assert.Equal(1, store.CommittedAssignments);
        Assert.Equal(1, store.SuccessAudits);
    }

    [Theory]
    [InlineData("permission_denied")]
    [InlineData("business_changed")]
    [InlineData("replacement_not_confirmed")]
    public async Task DenialOrConflictStoresOutcomeWithoutApplyingAssignment(string code)
    {
        var store = new SyntheticStore { Authorization = code == "permission_denied" ? false : true,
            Current = code == "business_changed" ? Draft with { AssignmentsRevision = "new" } : Draft,
            CurrentRouteVersionId = code == "replacement_not_confirmed" ? Guid.NewGuid() : null };
        var result = await Create(store).ConfirmAsync(Request(), CancellationToken.None);
        Assert.Equal(code, result.Code);
        Assert.Equal(0, store.CommittedAssignments);
        Assert.Equal(0, store.SuccessAudits);
        Assert.Equal(RouteAssignmentOperationStatus.Completed, store.Operation!.Status);
        Assert.Equal(code == "permission_denied" ? 1 : 0, store.DenialAudits);
    }

    [Fact]
    public async Task FailureRollsBackAndRetryCanApplyOnce()
    {
        var store = new SyntheticStore { FailOnApply = true };
        var service = Create(store);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ConfirmAsync(Request(), CancellationToken.None));
        Assert.Null(store.Operation);
        Assert.Equal(0, store.CommittedAssignments);
        Assert.Equal(0, store.SuccessAudits);
        store.FailOnApply = false;
        Assert.Equal("applied", (await service.ConfirmAsync(Request(), CancellationToken.None)).Code);
        Assert.Equal(1, store.CommittedAssignments);
    }

    [Fact]
    public async Task FailureSavingOutcomeRollsBackAssignmentAndAudit()
    {
        var store = new SyntheticStore { FailOnSave = true };
        var service = Create(store);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ConfirmAsync(Request(), CancellationToken.None));
        Assert.Null(store.Operation);
        Assert.Equal(0, store.CommittedAssignments);
        Assert.Equal(0, store.SuccessAudits);
        store.FailOnSave = false;
        Assert.Equal("applied", (await service.ConfirmAsync(Request(), CancellationToken.None)).Code);
        Assert.Equal(1, store.SuccessAudits);
    }

    [Fact]
    public async Task CannotConfirmAnotherActorsReview()
    {
        var store = new SyntheticStore();
        var result = await Create(store).ConfirmAsync(Request() with { ActorId = Guid.NewGuid() }, CancellationToken.None);
        Assert.Equal("review_unavailable", result.Code);
        Assert.Null(store.Operation);
        Assert.Equal(0, store.CommittedAssignments);
    }

    private static RouteConfirmationRequest Request() => new(Actor, Preview, "key", false);
    private static RouteConfirmationService Create(SyntheticStore store) => new(store, new RouteConfirmationPlanBuilder(new RouteConfirmationValidator()));

    // Este doble copia el estado por transacción; no prueba bloqueos ni persistencia SQL.
    private sealed class SyntheticStore : IRouteConfirmationTransactionRunner, IRouteConfirmationTransaction
    {
        public RouteAssignmentOperation? Operation { get; private set; }
        public RoutePreviewDraft Current { get; init; } = Draft;
        public bool? Authorization { get; init; } = true;
        public Guid? CurrentRouteVersionId { get; init; }
        public bool FailOnApply { get; set; }
        public bool FailOnSave { get; set; }
        public bool? CanRead { get; set; } = true;
        public int CommittedAssignments { get; private set; }
        public int SuccessAudits { get; private set; }
        public int DenialAudits { get; private set; }
        private RouteAssignmentOperation? working;
        private int stagedAssignments;
        private int stagedAudits;
        private int stagedDenials;

        public async Task<T> ExecuteAsync<T>(RouteConfirmationRequest request,
            Func<IRouteConfirmationTransaction, CancellationToken, Task<T>> action, CancellationToken token)
        {
            working = Clone(Operation);
            stagedAssignments = stagedAudits = stagedDenials = 0;
            var result = await action(this, token);
            Operation = Clone(working);
            CommittedAssignments += stagedAssignments;
            SuccessAudits += stagedAudits;
            DenialAudits += stagedDenials;
            return result;
        }
        public Task<RouteAssignmentOperation?> FindOperationForUpdateAsync(Guid actorId, string key, CancellationToken token) =>
            Task.FromResult(working?.ActorId == actorId && working.IdempotencyKey == key ? working : null);
        public Task<bool?> CanReadOperationAsync(Guid actorId, Guid studentId, CancellationToken token) => Task.FromResult(CanRead);
        public Task<RoutePreviewDraft?> FindPreviewForActorAsync(Guid actorId, Guid previewId, CancellationToken token) =>
            Task.FromResult<RoutePreviewDraft?>(actorId == Actor && previewId == Preview ? Draft : null);
        public Task<RouteConfirmationCurrentState> ReadForUpdateAsync(RoutePreviewDraft reviewed, CancellationToken token) =>
            Task.FromResult(new RouteConfirmationCurrentState(Current, Authorization, CurrentRouteVersionId));
        public Task SaveOperationAsync(RouteAssignmentOperation operation, CancellationToken token)
        {
            if (FailOnSave) throw new InvalidOperationException("Fallo sintético al guardar resultado");
            working = operation;
            return Task.CompletedTask;
        }
        public Task AuditDenialAsync(Guid actorId, Guid studentId, CancellationToken token) { stagedDenials++; return Task.CompletedTask; }
        public Task ApplyAndAuditAsync(RouteConfirmationPlan plan, CancellationToken token)
        {
            stagedAssignments++;
            if (FailOnApply) throw new InvalidOperationException("Fallo sintético");
            stagedAudits++;
            return Task.CompletedTask;
        }
        private static RouteAssignmentOperation? Clone(RouteAssignmentOperation? source)
        {
            if (source is null) return null;
            var copy = new RouteAssignmentOperation(source.Id, source.PreviewId, source.ActorId, source.IdempotencyKey,
                source.RequestFingerprint, source.Items.Select(x => x.StudentId).ToArray());
            foreach (var item in source.Items.Where(x => x.Status != RouteAssignmentOperationItemStatus.Pending))
                copy.RecordResult(item.StudentId, item.Status, item.Code!, item.Message!);
            return copy;
        }
    }
}
