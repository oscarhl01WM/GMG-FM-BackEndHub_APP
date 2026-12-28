using Hub.Business.Activities;
using Xunit;

namespace Hub.UnitTests.Activities;

public sealed class ActivityCriteriaTests
{
    [Fact]
    public void AcceptsConfirmedCriterionTypesAndGradeBounds()
    {
        Assert.True(ActivityCriteriaRules.IsValid([
            new("minimumGrade", 0), new("attendance", null), new("passFail", null), new("modules", null)]));
        Assert.True(ActivityCriteriaRules.IsValid([new("minimumGrade", 100)]));
        Assert.True(ActivityCriteriaRules.IsValid([]));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(101)]
    public void RejectsGradeOutsideConfirmedRange(int value) =>
        Assert.False(ActivityCriteriaRules.IsValid([new("minimumGrade", value)]));

    [Fact]
    public void RejectsUnknownDuplicateAndUnspecifiedThresholds()
    {
        Assert.False(ActivityCriteriaRules.IsValid([new("unknown", null)]));
        Assert.False(ActivityCriteriaRules.IsValid([new("attendance", null), new("attendance", null)]));
        Assert.False(ActivityCriteriaRules.IsValid([new("minimumGrade", null)]));
        Assert.False(ActivityCriteriaRules.IsValid([new("attendance", 80)]));
    }
}
