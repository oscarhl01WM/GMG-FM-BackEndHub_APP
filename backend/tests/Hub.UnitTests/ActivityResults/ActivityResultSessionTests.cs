using Hub.Business.ActivityResults;
using Hub.Models.Identity;
using Xunit;

namespace Hub.UnitTests.ActivityResults;

public sealed class ActivityResultSessionTests
{
    [Fact]
    public void SessionMustBelongToActorAndRemainUnrevokedAndUnexpired()
    {
        var actor = Guid.NewGuid(); var now = new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);
        var session = new UserSession { Id = Guid.NewGuid(), UserId = actor, CreatedAtUtc = now.AddHours(-1), ExpiresAtUtc = now.AddHours(1) };
        Assert.True(ActivityResultSessionRules.IsValid(session, actor, now));
        Assert.False(ActivityResultSessionRules.IsValid(session, Guid.NewGuid(), now));
        Assert.False(ActivityResultSessionRules.IsValid(session, actor, session.ExpiresAtUtc));
        session.RevokedAtUtc = now;
        Assert.False(ActivityResultSessionRules.IsValid(session, actor, now));
        Assert.False(ActivityResultSessionRules.IsValid(null, actor, now));
    }
}