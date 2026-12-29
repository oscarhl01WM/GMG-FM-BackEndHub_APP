using Hub.Business.ActivityResults;
using Hub.Repositories.ActivityResults;
using Xunit;

namespace Hub.UnitTests.ActivityResults;

public sealed class ClosedSyncEvidenceReaderTests
{
    [Theory]
    [InlineData(SyncCapabilityState.ClosedWithoutConfirmations, SyncEvidenceStatus.AuthoritativeAbsent)]
    [InlineData(SyncCapabilityState.SendingEnabled, SyncEvidenceStatus.Unavailable)]
    [InlineData(SyncCapabilityState.ConfirmationsImported, SyncEvidenceStatus.Unavailable)]
    [InlineData(SyncCapabilityState.Unknown, SyncEvidenceStatus.Unavailable)]
    public async Task ReturnsAbsenceOnlyForTheClosedAuthoritativeState(SyncCapabilityState state, SyncEvidenceStatus expected)
    {
        var source = new FakeState { State = state };
        var reader = new ClosedSyncEvidenceReader(source);
        Assert.Equal(expected, (await reader.ReadAsync(Guid.NewGuid(), default)).Status);
        Assert.Equal(1, source.Reads);
    }

    [Fact]
    public async Task RechecksTheStateAfterActivationAndImport()
    {
        var source = new FakeState { State = SyncCapabilityState.ClosedWithoutConfirmations };
        var reader = new ClosedSyncEvidenceReader(source);
        var assignment = Guid.NewGuid();
        Assert.Equal(SyncEvidenceStatus.AuthoritativeAbsent, (await reader.ReadAsync(assignment, default)).Status);
        source.State = SyncCapabilityState.SendingEnabled;
        Assert.Equal(SyncEvidenceStatus.Unavailable, (await reader.ReadAsync(assignment, default)).Status);
        source.State = SyncCapabilityState.ConfirmationsImported;
        Assert.Equal(SyncEvidenceStatus.Unavailable, (await reader.ReadAsync(assignment, default)).Status);
        Assert.Equal(3, source.Reads);
    }

    [Fact]
    public async Task ConcurrentActivationObservedByTheLockedSourceCannotBeReportedAsAbsent()
    {
        var source = new DelayedState();
        var reader = new ClosedSyncEvidenceReader(source);
        var read = reader.ReadAsync(Guid.NewGuid(), default);
        await source.Started.Task;
        source.State = SyncCapabilityState.SendingEnabled;
        source.Continue.TrySetResult();
        Assert.Equal(SyncEvidenceStatus.Unavailable, (await read).Status);
    }

    private sealed class DelayedState : ISyncCapabilityStateReader
    {
        public SyncCapabilityState State { get; set; } = SyncCapabilityState.ClosedWithoutConfirmations;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Continue { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<SyncCapabilityState> ReadLockedAsync(CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            await Continue.Task.WaitAsync(cancellationToken);
            return State;
        }
    }
    private sealed class FakeState : ISyncCapabilityStateReader
    {
        public SyncCapabilityState State { get; set; }
        public int Reads { get; private set; }
        public Task<SyncCapabilityState> ReadLockedAsync(CancellationToken cancellationToken)
        {
            Reads++;
            return Task.FromResult(State);
        }
    }
}