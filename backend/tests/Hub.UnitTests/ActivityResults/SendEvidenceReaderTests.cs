using Hub.Repositories.ActivityResults;
using Xunit;

namespace Hub.UnitTests.ActivityResults;

public sealed class SendEvidenceReaderTests
{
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
}
