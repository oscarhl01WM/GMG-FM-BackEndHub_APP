using Hub.Business.Activities;
using Hub.Business.ActivityTypes;
using Hub.Models.ActivityTypes;
using Xunit;

namespace Hub.UnitTests.Activities;

public sealed class ActivitySynchronizationTests
{
    private static readonly Guid Actor = Guid.Parse("10000000-0000-0000-0000-000000000001");
    private static readonly Guid TypeId = Guid.Parse("20000000-0000-0000-0000-000000000002");

    [Fact]
    public async Task EmptyTypesAreReportedWithoutCallingSource()
    {
        var source = new Source();
        var store = new Store();
        var service = new SynchronizeActivitiesService(new Types([]), source, store);

        var result = await service.SynchronizeAsync(Actor, CancellationToken.None);

        Assert.Equal("empty", result.Status);
        Assert.Equal(0, source.Calls);
        Assert.Equal(0, store.Applied);
    }

    [Fact]
    public async Task AppliesValidOptionsUsingReservedGenerationAndActor()
    {
        var source = new Source { Result = new(ActivitySourceReadStatus.Available, [new("one", "Uno", false)]) };
        var store = new Store();
        var service = new SynchronizeActivitiesService(new Types([CreateType()]), source, store);

        var result = await service.SynchronizeAsync(Actor, CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Equal(1, result.ProcessedTypes);
        Assert.Equal(1, result.UpdatedTypes);
        Assert.Equal(TypeId, store.TypeId);
        Assert.Equal(7, store.Generation);
        Assert.Equal(Actor, store.Actor);
        Assert.Equal("Uno", Assert.Single(store.Options!).Label);
    }

    [Fact]
    public async Task CriterionChangeDuringSynchronizationIsReportedAsConflict()
    {
        var store = new Store { ApplyResult = ActivitySynchronizationApplyResult.TypeChanged };
        var source = new Source { Result = new(ActivitySourceReadStatus.Available, []) };
        var result = await new SynchronizeActivitiesService(new Types([CreateType()]), source, store)
            .SynchronizeAsync(Actor, CancellationToken.None);
        Assert.Equal("type_changed", Assert.Single(result.Errors).Code);
        Assert.Equal(0, result.UpdatedTypes);
        Assert.Contains("attendance", store.ExpectedCriteria);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ModularCriterionAndPlaceholderAreForwardedWithoutChangingSynchronization(bool placeholder)
    {
        var type = CreateType();
        type.UpdateDefaults("""[{"kind":"modules","minimum":null}]""");
        type.UpdatePlaceholder(placeholder);
        var source = new Source { Result = new(ActivitySourceReadStatus.Available, []) };
        var store = new Store();
        var result = await new SynchronizeActivitiesService(new Types([type]), source, store).SynchronizeAsync(Actor, CancellationToken.None);
        Assert.Equal("completed", result.Status);
        Assert.Contains("modules", store.ExpectedCriteria);
    }

    [Fact]
    public async Task FailedSourceDoesNotApplyOrTreatFailureAsEmpty()
    {
        var source = new Source { Result = new(ActivitySourceReadStatus.Unavailable, null) };
        var store = new Store();
        var service = new SynchronizeActivitiesService(new Types([CreateType()]), source, store);

        var result = await service.SynchronizeAsync(Actor, CancellationToken.None);

        Assert.Equal("failed", result.Status);
        Assert.Equal(1, result.FailedTypes);
        Assert.Equal(0, store.Applied);
        Assert.Equal("source_unavailable", Assert.Single(result.Errors).Code);
    }

    [Fact]
    public async Task ValidEmptyOptionsAreApplied()
    {
        var source = new Source { Result = new(ActivitySourceReadStatus.Available, []) };
        var store = new Store();
        var service = new SynchronizeActivitiesService(new Types([CreateType()]), source, store);

        var result = await service.SynchronizeAsync(Actor, CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Equal(1, store.Applied);
        Assert.Empty(store.Options!);
    }

    [Fact]
    public async Task StaleGenerationIsReportedWithoutClaimingUpdate()
    {
        var source = new Source { Result = new(ActivitySourceReadStatus.Available, []) };
        var store = new Store { ApplyResult = ActivitySynchronizationApplyResult.Obsolete };
        var service = new SynchronizeActivitiesService(new Types([CreateType()]), source, store);

        var result = await service.SynchronizeAsync(Actor, CancellationToken.None);

        Assert.Equal("failed", result.Status);
        Assert.Equal(0, result.UpdatedTypes);
        Assert.Equal("obsolete", Assert.Single(result.Errors).Code);
    }

    [Fact]
    public async Task CancellationNeverAppliesAResponse()
    {
        using var cancellation = new CancellationTokenSource();
        var source = new Source { Result = new(ActivitySourceReadStatus.Available, []), OnRead = cancellation.Cancel };
        var store = new Store();
        var service = new SynchronizeActivitiesService(new Types([CreateType()]), source, store);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.SynchronizeAsync(Actor, cancellation.Token));

        Assert.Equal(0, store.Applied);
    }


    [Fact]
    public async Task NonSelectionPropertyIsNotAppliedAsEmptyList()
    {
        var source = new Source { Result = new(ActivitySourceReadStatus.NoOptions, null) };
        var store = new Store();
        var service = new SynchronizeActivitiesService(new Types([CreateType()]), source, store);

        var result = await service.SynchronizeAsync(Actor, CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Equal(0, store.Applied);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public async Task MissingOptionsAreInvalidInsteadOfAnEmptyList()
    {
        var source = new Source { Result = new(ActivitySourceReadStatus.Available, null) };
        var store = new Store();
        var service = new SynchronizeActivitiesService(new Types([CreateType()]), source, store);

        var result = await service.SynchronizeAsync(Actor, CancellationToken.None);

        Assert.Equal("failed", result.Status);
        Assert.Equal("invalid_response", Assert.Single(result.Errors).Code);
        Assert.Equal(0, store.Applied);
    }

    [Fact]
    public async Task SynchronizationRequiresActor()
    {
        var service = new SynchronizeActivitiesService(new Types([]), new Source(), new Store());
        await Assert.ThrowsAsync<ArgumentException>(() => service.SynchronizeAsync(Guid.Empty, CancellationToken.None));
    }

    [Fact]
    public async Task FailureForOneTypeDoesNotPreventAnotherTypeFromBeingApplied()
    {
        var secondId = Guid.Parse("20000000-0000-0000-0000-000000000003");
        var second = new ActivityType(secondId, "Talleres", "workshops", "select");
        second.UpdateDefaults("""[{"kind":"attendance","minimum":null}]""");
        var source = new PerTypeSource();
        var store = new Store();
        var service = new SynchronizeActivitiesService(new Types([CreateType(), second]), source, store);

        var result = await service.SynchronizeAsync(Actor, CancellationToken.None);

        Assert.Equal("completed_with_errors", result.Status);
        Assert.Equal(2, result.ProcessedTypes);
        Assert.Equal(1, result.UpdatedTypes);
        Assert.Equal(1, result.FailedTypes);
        Assert.Equal(TypeId, Assert.Single(result.Errors).TypeId);
        Assert.Equal(secondId, store.TypeId);
    }

    private sealed class PerTypeSource : IActivitySourceReader
    {
        public Task<ActivitySourceReadResult> ReadAsync(string name, string type, CancellationToken token) =>
            Task.FromResult(name == "courses"
                ? new ActivitySourceReadResult(ActivitySourceReadStatus.Unavailable, null)
                : new ActivitySourceReadResult(ActivitySourceReadStatus.Available, []));
    }


    [Fact]
    public async Task LaterSynchronizationMakesEarlierResponseObsolete()
    {
        var source = new DelayedSource();
        var store = new GenerationStore();
        var service = new SynchronizeActivitiesService(new Types([CreateType()]), source, store);

        var first = service.SynchronizeAsync(Actor, CancellationToken.None);
        await source.FirstStarted.Task;
        var second = await service.SynchronizeAsync(Actor, CancellationToken.None);
        source.FirstReply.SetResult(new(ActivitySourceReadStatus.Available, [new("old", "Anterior", false)]));
        var earlier = await first;

        Assert.Equal("completed", second.Status);
        Assert.Equal("failed", earlier.Status);
        Assert.Equal("obsolete", Assert.Single(earlier.Errors).Code);
        Assert.Equal("Nuevo", store.LastLabel);
    }

    private sealed class DelayedSource : IActivitySourceReader
    {
        private int calls;
        public TaskCompletionSource<bool> FirstStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<ActivitySourceReadResult> FirstReply { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<ActivitySourceReadResult> ReadAsync(string name, string type, CancellationToken token)
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                FirstStarted.SetResult(true);
                return FirstReply.Task;
            }
            return Task.FromResult(new ActivitySourceReadResult(ActivitySourceReadStatus.Available, [new("new", "Nuevo", false)]));
        }
    }

    private sealed class GenerationStore : IActivitySynchronizationStore
    {
        private long generation;
        public string? LastLabel { get; private set; }

        public Task<long> ReserveGenerationAsync(Guid typeId, CancellationToken token) =>
            Task.FromResult(Interlocked.Increment(ref generation));

        public Task<ActivitySynchronizationApplyResult> ApplyWithCriterionAsync(Guid typeId, long generation, string expectedCriteria,
            IReadOnlyList<ActivitySourceOption> options, Guid actorId, CancellationToken token) => ApplyAsync(typeId, generation, options, actorId, token);

        public Task<ActivitySynchronizationApplyResult> ApplyAsync(Guid typeId, long value,
            IReadOnlyList<ActivitySourceOption> options, Guid actorId, CancellationToken token)
        {
            if (value != Interlocked.Read(ref generation)) return Task.FromResult(ActivitySynchronizationApplyResult.Obsolete);
            LastLabel = Assert.Single(options).Label;
            return Task.FromResult(ActivitySynchronizationApplyResult.Updated);
        }
    }

    private static ActivityType CreateType()
    {
        var type = new ActivityType(TypeId, "Cursos", "courses", "select");
        type.UpdateDefaults("""[{"kind":"attendance","minimum":null}]""");
        return type;
    }

    [Fact]
    public async Task TypeWithoutCriterionIsSkipped()
    {
        var source = new Source();
        var store = new Store();
        var result = await new SynchronizeActivitiesService(new Types([new ActivityType(TypeId, "Cursos", "courses", "select")]), source, store)
            .SynchronizeAsync(Actor, CancellationToken.None);
        Assert.Equal("empty", result.Status);
        Assert.Equal(1, result.SkippedTypes);
        Assert.Equal("missing_default_criterion", Assert.Single(result.Skipped).Code);
        Assert.Equal(0, source.Calls);
    }

    private sealed class Types(IReadOnlyList<ActivityType> values) : IActivityTypeRepository
    {
        public Task<IReadOnlyList<ActivityType>> ListAsync(CancellationToken token) => Task.FromResult(values);
        public Task<ActivityType?> FindByIdAsync(Guid id, CancellationToken token) => throw new NotSupportedException();
        public Task<ActivityTypeWriteResult> CreateAsync(ActivityType item, IReadOnlyList<string> names, CancellationToken token) => throw new NotSupportedException();
        public Task<ActivityTypeWriteResult> UpdateConfigurationAsync(ActivityType item, byte[] version, IReadOnlyList<string> names, CancellationToken token) => throw new NotSupportedException();

        public Task<ActivityTypeWriteResult> UpdateAsync(ActivityType item, byte[] version, CancellationToken token) => throw new NotSupportedException();
    }

    private sealed class Source : IActivitySourceReader
    {
        public ActivitySourceReadResult Result { get; init; } = new(ActivitySourceReadStatus.NoOptions, null);
        public Action? OnRead { get; init; }
        public int Calls { get; private set; }

        public Task<ActivitySourceReadResult> ReadAsync(string internalName, string expectedPropertyType, CancellationToken token)
        {
            Calls++;
            OnRead?.Invoke();
            return Task.FromResult(Result);
        }
    }

    private sealed class Store : IActivitySynchronizationStore
    {
        public int Applied { get; private set; }
        public string ExpectedCriteria { get; private set; } = "";
        public Guid TypeId { get; private set; }
        public long Generation { get; private set; }
        public Guid Actor { get; private set; }
        public IReadOnlyList<ActivitySourceOption>? Options { get; private set; }
        public ActivitySynchronizationApplyResult ApplyResult { get; init; } = ActivitySynchronizationApplyResult.Updated;

        public Task<long> ReserveGenerationAsync(Guid typeId, CancellationToken token) => Task.FromResult(7L);

        public Task<ActivitySynchronizationApplyResult> ApplyWithCriterionAsync(Guid typeId, long generation, string expectedCriteria,
            IReadOnlyList<ActivitySourceOption> options, Guid actorId, CancellationToken token)
        {
            ExpectedCriteria = expectedCriteria;
            return ApplyAsync(typeId, generation, options, actorId, token);
        }

        public Task<ActivitySynchronizationApplyResult> ApplyAsync(Guid typeId, long generation,
            IReadOnlyList<ActivitySourceOption> options, Guid actorId, CancellationToken token)
        {
            Applied++;
            TypeId = typeId;
            Generation = generation;
            Actor = actorId;
            Options = options;
            return Task.FromResult(ApplyResult);
        }
    }
}
