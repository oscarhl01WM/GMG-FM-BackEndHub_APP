using Hub.Business.RouteAssignments;
using Xunit;

namespace Hub.UnitTests.RouteAssignments;

public sealed class ActivityRetirementSendTests
{
    [Theory]
    [InlineData("queued", RetirementSendAction.CancelBeforeRetiring)]
    [InlineData("dispatching", RetirementSendAction.Wait)]
    [InlineData("unknown", RetirementSendAction.Wait)]
    [InlineData("confirmed", RetirementSendAction.Unavailable)]
    [InlineData("invalid", RetirementSendAction.Unavailable)]
    [InlineData(null, RetirementSendAction.Unavailable)]
    public void BarrierRequiresCancellationOrResolution(string? state, RetirementSendAction expected) =>
        Assert.Equal(expected, SendRetirementPolicy.Decide(state));
}
