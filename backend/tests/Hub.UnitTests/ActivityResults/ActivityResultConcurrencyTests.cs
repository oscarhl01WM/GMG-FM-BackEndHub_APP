using Hub.Business.ActivityResults;
using Xunit;

namespace Hub.UnitTests.ActivityResults;

public sealed class ActivityResultConcurrencyTests
{
    [Theory]
    [InlineData("none", null, true)]
    [InlineData("none", "eaf72d17-0537-4f50-8f44-23293d7bd7e9", false)]
    [InlineData("eaf72d17-0537-4f50-8f44-23293d7bd7e9", null, false)]
    [InlineData("eaf72d17-0537-4f50-8f44-23293d7bd7e9", "eaf72d17-0537-4f50-8f44-23293d7bd7e9", true)]
    [InlineData("eaf72d17-0537-4f50-8f44-23293d7bd7e9", "c67fc2bf-3188-4c1a-9c56-f5fc04025053", false)]
    public void WriteRequiresTheExactObservedVersion(string expected, string? current, bool matches)
    {
        Assert.Equal(matches, ActivityResultWriteGuards.VersionMatches(expected, current is null ? null : Guid.Parse(current)));
    }

    [Fact]
    public void InvalidVersionDoesNotMatchMissingOrExistingResult()
    {
        Assert.False(ActivityResultWriteGuards.VersionMatches("", null));
        Assert.False(ActivityResultWriteGuards.VersionMatches("bogus", Guid.NewGuid()));
        Assert.False(ActivityResultWriteGuards.VersionMatches(Guid.Empty.ToString(), Guid.Empty));
    }
}