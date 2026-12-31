using Hub.Models.Identity;
using Hub.Repositories.DirectActivityAssignments;
using Xunit;
namespace Hub.UnitTests.DirectActivityAssignments;

public sealed class DirectActivityAssignmentSessionTests
{
    [Fact]
    public void RequiresSameActorLiveSessionAndStrictExpiration()
    {
        var actor=Guid.NewGuid(); var now=DateTimeOffset.UtcNow;
        var session=new UserSession{Id=Guid.NewGuid(),UserId=actor,CreatedAtUtc=now.AddHours(-1),ExpiresAtUtc=now.AddMinutes(1)};
        Assert.True(DirectActivityAssignmentSessionValidator.IsValid(session,actor,now));
        Assert.False(DirectActivityAssignmentSessionValidator.IsValid(session,Guid.NewGuid(),now));
        Assert.False(DirectActivityAssignmentSessionValidator.IsValid(session,actor,session.ExpiresAtUtc));
        session.RevokedAtUtc=now;
        Assert.False(DirectActivityAssignmentSessionValidator.IsValid(session,actor,now));
        Assert.False(DirectActivityAssignmentSessionValidator.IsValid(null,actor,now));
    }
}
