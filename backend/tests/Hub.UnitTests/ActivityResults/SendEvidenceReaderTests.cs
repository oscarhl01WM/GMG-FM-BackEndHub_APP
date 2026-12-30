using Hub.Business.ActivityResults;
using Hub.Repositories.ActivityResults;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Hub.UnitTests.ActivityResults;

public sealed class SendEvidenceReaderTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnverifiedHistoryNeverReportsAbsenceEvenWhenSendingIsEnabled(bool enabled)
    {
        await using var db = new HubDbContext(new DbContextOptionsBuilder<HubDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var capability = new ClosedState();
        var reader = new SyncEvidenceReader(db, capability, new Safety(enabled, false));
        var evidence = await reader.ReadAsync(Guid.NewGuid(), default);
        Assert.Equal(SyncEvidenceStatus.Unavailable, evidence.Status);
        Assert.Equal(0, capability.Reads);
        var values = new ActivityResultValues(null, [], []);
        Assert.Throws<InvalidOperationException>(() => ActivityResultProtectionPolicy.CanApply(Guid.NewGuid(), evidence, values, values, false));
    }

    [Fact]
    public async Task VerifiedHistoryStillRequiresAnAuthorizedSqlTransaction()
    {
        await using var db = new HubDbContext(new DbContextOptionsBuilder<HubDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var reader = new SyncEvidenceReader(db, new ClosedState(), new Safety(true, true));
        await Assert.ThrowsAsync<InvalidOperationException>(() => reader.ReadAsync(Guid.NewGuid(), default));
    }

    [Fact]
    public void MissingOrMismatchedBarrierNeverProvesAbsence()
    {
        var operation = Guid.NewGuid();
        Assert.True(SyncEvidenceReader.BarriersMatch(null, []));
        Assert.True(SyncEvidenceReader.BarriersMatch(operation, [operation]));
        Assert.False(SyncEvidenceReader.BarriersMatch(null, [operation]));
        Assert.False(SyncEvidenceReader.BarriersMatch(operation, []));
        Assert.False(SyncEvidenceReader.BarriersMatch(operation, [Guid.NewGuid()]));
        Assert.False(SyncEvidenceReader.BarriersMatch(operation, [operation, Guid.NewGuid()]));
        Assert.False(SyncEvidenceReader.BarriersMatch(Guid.Empty, [Guid.Empty]));
    }

    private sealed class ClosedState : ISyncCapabilityStateReader
    {
        public int Reads { get; private set; }
        public Task<SyncCapabilityState> ReadLockedAsync(CancellationToken token)
        { Reads++; return Task.FromResult(SyncCapabilityState.ClosedWithoutConfirmations); }
    }
    private sealed class Safety(bool enabled, bool historyVerified) : IActivitySendSafetyPolicy
    {
        public bool Enabled => enabled;
        public bool HistoryVerified => historyVerified;
    }
}
