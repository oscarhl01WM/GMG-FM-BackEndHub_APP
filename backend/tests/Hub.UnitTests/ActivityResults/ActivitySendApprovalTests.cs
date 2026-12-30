using Hub.Api.ActivityResults;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Hub.UnitTests.ActivityResults;

public sealed class ActivitySendApprovalTests
{
    [Fact]
    public void RealDispatchAndVerifiedHistoryAreDisabledWithoutExplicitEnvironmentConfiguration()
    {
        var defaults = new EnvironmentActivitySendSafetyPolicy(new ConfigurationBuilder().Build());
        Assert.False(defaults.Enabled);
        Assert.False(defaults.HistoryVerified);
        var enabled = new EnvironmentActivitySendSafetyPolicy(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["HubSpot:ActivitySend:Enabled"] = "true",
            ["HubSpot:ActivitySend:HistoryVerified"] = "true"
        }).Build());
        Assert.True(enabled.Enabled);
        Assert.True(enabled.HistoryVerified);
    }
}
