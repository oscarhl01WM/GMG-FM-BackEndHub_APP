using Hub.Business.ActivityResults;
using Hub.Models.ActivityResults;
using Xunit;

namespace Hub.UnitTests.ActivityResults;

public sealed class SendBarrierTests
{
    [Theory]
    [InlineData(SendState.Queued)]
    [InlineData(SendState.Dispatching)]
    [InlineData(SendState.Unknown)]
    public void PendingAndUncertainStatesKeepTheBarrier(SendState state) =>
        Assert.True(SendBarrierPolicy.IsActive(state));

    [Theory]
    [InlineData(SendState.Confirmed)]
    [InlineData(SendState.AlreadyPresent)]
    [InlineData(SendState.FailedNotApplied)]
    [InlineData(SendState.Cancelled)]
    public void TerminalStatesDoNotKeepTheTemporaryBarrier(SendState state) =>
        Assert.False(SendBarrierPolicy.IsActive(state));

    [Fact]
    public void UnrecognizedStateFailsClosed() => Assert.True(SendBarrierPolicy.IsActive((SendState)999));

    [Fact]
    public void ConflictsForTheSameAssignmentOrAnySharedResource()
    {
        var id = Guid.NewGuid();
        Assert.True(SendBarrierPolicy.Conflicts(id, ["account/deal/property"], id, ["other"]));
        Assert.True(SendBarrierPolicy.Conflicts(id, ["account/deal/property"], Guid.NewGuid(), ["account/deal/property"]));
        Assert.False(SendBarrierPolicy.Conflicts(id, ["account/deal/a"], Guid.NewGuid(), ["account/deal/b"]));
    }

    [Fact]
    public void RejectsMissingIdentityOrResources()
    {
        var id = Guid.NewGuid();
        Assert.Throws<ArgumentException>(() => SendBarrierPolicy.Conflicts(Guid.Empty, ["a"], id, ["b"]));
        Assert.Throws<ArgumentException>(() => SendBarrierPolicy.Conflicts(id, [], Guid.NewGuid(), ["b"]));
        Assert.Throws<ArgumentException>(() => SendBarrierPolicy.Conflicts(id, [" "], Guid.NewGuid(), ["b"]));
    }
}
