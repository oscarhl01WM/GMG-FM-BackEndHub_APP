using Hub.Models.ActivityResults;
using Xunit;

namespace Hub.UnitTests.ActivityResults;

public sealed class ActivityResultModelTests
{
    [Fact]
    public void RevisionKeepsOriginalValuesAndActorWhenResultChanges()
    {
        var assignment = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var now = new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);
        var result = new ActivityResult(Guid.NewGuid(), assignment, Guid.NewGuid(), "{\"criterionValue\":70}");
        var revision = new ActivityResultRevision(Guid.NewGuid(), result.Id, actor, now, result.Values);
        var previousVersion = result.Version;
        result.Replace(Guid.NewGuid(), "{\"criterionValue\":90}");
        Assert.Equal(assignment, result.AssignmentId);
        Assert.NotEqual(previousVersion, result.Version);
        Assert.Equal("{\"criterionValue\":70}", revision.Values);
        Assert.Equal(actor, revision.ActorId);
        Assert.Equal(now, revision.CreatedAt);
        Assert.Equal("{\"criterionValue\":90}", result.Values);
    }

    [Fact]
    public void RejectsMissingIdentitiesAndMalformedValues()
    {
        Assert.Throws<ArgumentException>(() => new ActivityResult(Guid.Empty, Guid.NewGuid(), Guid.NewGuid(), "{}"));
        Assert.Throws<ArgumentException>(() => new ActivityResult(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "invalid"));
        Assert.Throws<ArgumentException>(() => new ActivityResultRevision(Guid.NewGuid(), Guid.NewGuid(), Guid.Empty, DateTimeOffset.UtcNow, "{}"));
    }
}