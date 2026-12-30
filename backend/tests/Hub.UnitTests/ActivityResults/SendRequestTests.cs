using Hub.Models.ActivityResults;
using Xunit;

namespace Hub.UnitTests.ActivityResults;

public sealed class SendRequestTests
{
    [Fact]
    public void RequestRetainsAcceptedIdentityAndFrozenValues()
    {
        var operation = Guid.NewGuid();
        var assignment = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var version = Guid.NewGuid();
        var time = DateTimeOffset.UtcNow;
        var request = new SendRequest(operation, assignment, "deal-123", actor, time, version, "{\"cantidad\":0}");
        Assert.Equal(operation, request.OperationId);
        Assert.Equal(assignment, request.AssignmentId);
        Assert.Equal("deal-123", request.BusinessCrmId);
        Assert.Equal(actor, request.ActorId);
        Assert.Equal(time, request.AcceptedAt);
        Assert.Equal(version, request.ResultVersion);
        Assert.Equal("{\"cantidad\":0}", request.FrozenValues);
        Assert.Equal(SendState.Queued, request.State);
    }

    [Fact]
    public void RequiresIdentitiesDestinationVersionAndValidObject()
    {
        var id = Guid.NewGuid();
        Assert.Throws<ArgumentException>(() => new SendRequest(Guid.Empty, id, "deal", id, DateTimeOffset.UtcNow, id, "{}"));
        Assert.Throws<ArgumentException>(() => new SendRequest(id, Guid.Empty, "deal", id, DateTimeOffset.UtcNow, id, "{}"));
        Assert.Throws<ArgumentException>(() => new SendRequest(id, id, " ", id, DateTimeOffset.UtcNow, id, "{}"));
        Assert.Throws<ArgumentException>(() => new SendRequest(id, id, "deal", Guid.Empty, DateTimeOffset.UtcNow, id, "{}"));
        Assert.Throws<ArgumentException>(() => new SendRequest(id, id, "deal", id, DateTimeOffset.UtcNow, Guid.Empty, "{}"));
        Assert.Throws<ArgumentException>(() => new SendRequest(id, id, "deal", id, DateTimeOffset.UtcNow, id, "[]"));
    }
}
