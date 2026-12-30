using Hub.Business.ActivityResults;
using Hub.Models.ActivityResults;
using Xunit;

namespace Hub.UnitTests.ActivityResults;

public sealed class SendDispatchStateTests
{
    [Theory]
    [InlineData(SendState.Queued, SendState.Dispatching)]
    [InlineData(SendState.Queued, SendState.AlreadyPresent)]
    [InlineData(SendState.Queued, SendState.FailedNotApplied)]
    [InlineData(SendState.Queued, SendState.Cancelled)]
    [InlineData(SendState.Dispatching, SendState.Confirmed)]
    [InlineData(SendState.Dispatching, SendState.FailedNotApplied)]
    [InlineData(SendState.Dispatching, SendState.Unknown)]
    public void AllowsOnlySpecifiedOrdinaryTransitions(SendState from, SendState to) =>
        Assert.True(SendDispatchState.CanTransition(from, to));

    [Theory]
    [InlineData(SendState.Dispatching, SendState.Queued)]
    [InlineData(SendState.Dispatching, SendState.Cancelled)]
    [InlineData(SendState.Unknown, SendState.Queued)]
    [InlineData(SendState.Unknown, SendState.Confirmed)]
    [InlineData(SendState.Cancelled, SendState.Dispatching)]
    [InlineData(SendState.Confirmed, SendState.Dispatching)]
    public void RejectsUnsafeAndReconciliationTransitions(SendState from, SendState to) =>
        Assert.False(SendDispatchState.CanTransition(from, to));

    [Fact]
    public void RecoveryAfterDispatchIsUncertainAndNeverQueuesAnotherAttempt()
    {
        Assert.Equal(SendState.Unknown, SendDispatchState.RecoverAfterInterruption(SendState.Dispatching));
        Assert.Equal(SendState.Queued, SendDispatchState.RecoverAfterInterruption(SendState.Queued));
        Assert.Equal(SendState.Unknown, SendDispatchState.RecoverAfterInterruption(SendState.Unknown));
        Assert.Throws<ArgumentOutOfRangeException>(() => SendDispatchState.RecoverAfterInterruption((SendState)999));
    }
}
