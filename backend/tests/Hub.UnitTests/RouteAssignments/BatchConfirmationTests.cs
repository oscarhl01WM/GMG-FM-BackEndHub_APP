using Hub.Business.RouteAssignments;
using Hub.Models.RouteAssignments;
using Xunit;

namespace Hub.UnitTests.RouteAssignments;

public sealed class BatchConfirmationTests
{
    private static readonly Guid Actor = Guid.NewGuid();
    private static readonly Guid Preview = Guid.NewGuid();
    private static readonly Guid A = Guid.NewGuid();
    private static readonly Guid B = Guid.NewGuid();
    private static readonly Guid C = Guid.NewGuid();

    [Fact]
    public void OperationFingerprintChangesWhenPreviewOrReplacementDecisionChanges()
    {
        var request = Request();
        var fingerprint = BatchRouteOperationPolicy.Fingerprint(request);
        Assert.True(BatchRouteOperationPolicy.IsValid(request));
        Assert.NotEqual(fingerprint, BatchRouteOperationPolicy.Fingerprint(request with { ConfirmReplacement = true }));
        Assert.NotEqual(fingerprint, BatchRouteOperationPolicy.Fingerprint(request with { PreviewId = Guid.NewGuid() }));
        Assert.False(BatchRouteOperationPolicy.IsValid(request with { IdempotencyKey = " " }));
    }

    [Theory]
    [InlineData("business_ineligible", RouteAssignmentOperationItemStatus.Skipped)]
    [InlineData("permission_denied", RouteAssignmentOperationItemStatus.Skipped)]
    [InlineData("approval_unavailable", RouteAssignmentOperationItemStatus.Failed)]
    public void ReviewOmissionsKeepTheirDistinctFinalOutcome(string code, RouteAssignmentOperationItemStatus expected) =>
        Assert.Equal(expected, BatchRouteOperationPolicy.OmissionStatus(code));

    [Theory]
    [InlineData("permission_denied")]
    [InlineData("business_changed")]
    [InlineData("replacement_not_confirmed")]
    public async Task ProcessesEligibleBusinessesAndKeepsDenialsAsIndividualOutcomes(string code)
    {
        var processor = new Processor { Outcomes = { [B] = new(code, false) } };
        var result = await new BatchRouteAssignmentService(processor).ConfirmAsync(Request(), CancellationToken.None);
        Assert.Equal("completed", result.Code);
        Assert.Equal("applied", result.Items.Single(x => x.StudentId == A).Code);
        Assert.Equal(code, result.Items.Single(x => x.StudentId == B).Code);
        Assert.Equal("applied", result.Items.Single(x => x.StudentId == C).Code);
        Assert.Equal(2, processor.AppliedCount);
    }

    [Fact]
    public async Task BusinessFailureIsRecordedAndOtherBusinessesContinue()
    {
        var processor = new Processor { ThrowOn = B };
        var result = await new BatchRouteAssignmentService(processor).ConfirmAsync(Request(), CancellationToken.None);
        Assert.Equal("failed", result.Items.Single(x => x.StudentId == B).Code);
        Assert.Equal("applied", result.Items.Single(x => x.StudentId == C).Code);
        Assert.Equal(2, processor.AppliedCount);
    }

    [Theory]
    [InlineData("route_changed")]
    [InlineData("route_activity_hidden")]
    [InlineData("activity_configuration_invalid")]
    public async Task ChangedRouteStopsRemainingBusinessesButKeepsPreviouslyAppliedOnes(string code)
    {
        var processor = new Processor { Outcomes = { [B] = new(code, true) } };
        var result = await new BatchRouteAssignmentService(processor).ConfirmAsync(Request(), CancellationToken.None);
        Assert.Equal("review_changed", result.Code);
        Assert.Equal("applied", result.Items.Single(x => x.StudentId == A).Code);
        Assert.Equal(code, result.Items.Single(x => x.StudentId == B).Code);
        Assert.DoesNotContain(result.Items, x => x.StudentId == C);
        Assert.Equal(1, processor.AppliedCount);
    }

    [Fact]
    public async Task RepeatingSameKeyDoesNotApplyAnyBusinessTwice()
    {
        var processor = new Processor();
        var service = new BatchRouteAssignmentService(processor);
        var first = await service.ConfirmAsync(Request(), CancellationToken.None);
        var second = await service.ConfirmAsync(Request(), CancellationToken.None);
        Assert.Equal(first.OperationId, second.OperationId);
        Assert.Equal(3, processor.AppliedCount);
    }

    [Fact]
    public async Task ConcurrentRetriesReuseCommittedBusinessResults()
    {
        var processor = new ConcurrentProcessor();
        var service = new BatchRouteAssignmentService(processor);
        var results = await Task.WhenAll(service.ConfirmAsync(Request(), CancellationToken.None),
            service.ConfirmAsync(Request(), CancellationToken.None));
        Assert.Equal(results[0].OperationId, results[1].OperationId);
        Assert.Equal(3, processor.AppliedCount);
    }

    [Fact]
    public async Task GlobalFailureStopsProcessingInsteadOfInventingABusinessFailure()
    {
        var processor = new Processor { ThrowGlobalOn = B };
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new BatchRouteAssignmentService(processor).ConfirmAsync(Request(), CancellationToken.None));
        Assert.Equal(1, processor.AppliedCount);
    }

    [Fact]
    public async Task InconsistentGlobalConflictStopsWithoutProcessingMoreBusinesses()
    {
        var processor = new Processor { Outcomes = { [B] = new("route_activity_hidden", false) } };
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new BatchRouteAssignmentService(processor).ConfirmAsync(Request(), CancellationToken.None));
        Assert.Equal(1, processor.AppliedCount);
    }

    [Fact]
    public async Task ConflictingKeyDoesNotProcessAnyBusiness()
    {
        var processor = new Processor { StartCode = "idempotency_conflict" };
        var result = await new BatchRouteAssignmentService(processor).ConfirmAsync(Request(), CancellationToken.None);
        Assert.Equal("idempotency_conflict", result.Code);
        Assert.Empty(result.Items);
        Assert.Equal(0, processor.AppliedCount);
    }

    private static BatchRouteConfirmationRequest Request() => new(Actor, Preview, "key", false);

    // Doble por negocio: las garantías de bloqueo y rollback reales se validarán en SQL.
    private sealed class Processor : IBatchRouteAssignmentProcessor
    {
        private readonly Guid operationId = Guid.NewGuid();
        private readonly Dictionary<Guid, BatchRouteItemResult> results = [];
        private bool invalidated;
        public Dictionary<Guid, BatchRouteStep> Outcomes { get; } = [];
        public string StartCode { get; init; } = "ready";
        public Guid? ThrowOn { get; init; }
        public Guid? ThrowGlobalOn { get; init; }
        public int AppliedCount { get; private set; }
        public Task<BatchRouteStart> StartAsync(BatchRouteConfirmationRequest request, CancellationToken token) =>
            Task.FromResult(new BatchRouteStart(StartCode, operationId, [A, B, C]));
        public Task<BatchRouteStep> ProcessBusinessAsync(Guid actorId, Guid operation, Guid studentId, CancellationToken token)
        {
            Assert.Equal(Actor, actorId); Assert.Equal(operationId, operation);
            if (invalidated) return Task.FromResult(new BatchRouteStep("route_changed", true));
            if (results.TryGetValue(studentId, out var existing)) return Task.FromResult(new BatchRouteStep(existing.Code, false));
            if (studentId == ThrowGlobalOn) throw new InvalidOperationException("fallo global sintético");
            if (studentId == ThrowOn) throw new BatchBusinessException();
            var outcome = Outcomes.GetValueOrDefault(studentId) ?? new("applied", false);
            results[studentId] = new(studentId, outcome.Code);
            if (outcome.Code == "applied") AppliedCount++;
            invalidated = outcome.StopRemaining;
            return Task.FromResult(outcome);
        }
        public Task RecordFailureAsync(Guid actorId, Guid operation, Guid studentId, CancellationToken token)
        { results.TryAdd(studentId, new(studentId, "failed")); return Task.CompletedTask; }
        public Task<BatchRouteResult> GetResultAsync(Guid actorId, Guid operation, CancellationToken token) =>
            Task.FromResult(new BatchRouteResult(operationId, invalidated ? "review_changed" : "completed", results.Values.ToArray()));
    }

    private sealed class ConcurrentProcessor : IBatchRouteAssignmentProcessor
    {
        private readonly Guid operationId = Guid.NewGuid();
        private readonly SemaphoreSlim gate = new(1, 1);
        private readonly Dictionary<Guid, BatchRouteItemResult> results = [];
        public int AppliedCount { get; private set; }
        public Task<BatchRouteStart> StartAsync(BatchRouteConfirmationRequest request, CancellationToken token) =>
            Task.FromResult(new BatchRouteStart("ready", operationId, [A, B, C]));
        public async Task<BatchRouteStep> ProcessBusinessAsync(Guid actorId, Guid operation, Guid studentId, CancellationToken token)
        {
            await gate.WaitAsync(token);
            try
            {
                await Task.Yield();
                if (!results.ContainsKey(studentId)) { results.Add(studentId, new(studentId, "applied")); AppliedCount++; }
                return new("applied", false);
            }
            finally { gate.Release(); }
        }
        public Task RecordFailureAsync(Guid actorId, Guid operation, Guid studentId, CancellationToken token) => throw new NotSupportedException();
        public async Task<BatchRouteResult> GetResultAsync(Guid actorId, Guid operation, CancellationToken token)
        {
            await gate.WaitAsync(token);
            try { return new(operationId, results.Count == 3 ? "completed" : "processing", results.Values.ToArray()); }
            finally { gate.Release(); }
        }
    }
}
