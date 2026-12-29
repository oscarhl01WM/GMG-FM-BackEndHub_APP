using Hub.Business.RouteAssignments;
using Xunit;

namespace Hub.UnitTests.RouteAssignments;

public sealed class ActivityRetirementReasonTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Motivo válido")]
    public void OptionalValidTextIsAccepted(string? value) => Assert.True(ActivityRetirementReason.IsValid(value));

    [Fact]
    public void CountsUnicodeScalarsRatherThanUtf16Units()
    {
        Assert.True(ActivityRetirementReason.IsValid(string.Concat(Enumerable.Repeat("😀", 500))));
        Assert.False(ActivityRetirementReason.IsValid(string.Concat(Enumerable.Repeat("😀", 501))));
        Assert.True(ActivityRetirementReason.IsValid(string.Concat(Enumerable.Repeat("e\u0301", 250))));
        Assert.False(ActivityRetirementReason.IsValid(string.Concat(Enumerable.Repeat("e\u0301", 251))));
        Assert.True(ActivityRetirementReason.IsValid(new string('a', 500)));
        Assert.False(ActivityRetirementReason.IsValid(new string('a', 501)));
    }

    [Fact]
    public void RejectsUnpairedSurrogates()
    {
        var high = new string((char)0xD800, 1);
        var low = new string((char)0xDC00, 1);
        Assert.False(ActivityRetirementReason.IsValid(high));
        Assert.False(ActivityRetirementReason.IsValid(low));
        Assert.False(ActivityRetirementReason.IsValid("a" + high + "b"));
    }
}
