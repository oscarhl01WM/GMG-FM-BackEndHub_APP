using Hub.Business.Activities;
using Xunit;

namespace Hub.UnitTests.Activities;

public sealed class ActivityCriteriaTests
{
    [Fact]
    public void AcceptsConfirmedCriterionTypesAndGradeBounds()
    {
        Assert.True(ActivityCriteriaRules.IsValid([new("minimumGrade", 0)]));
        Assert.True(ActivityCriteriaRules.IsValid([new("attendance", null)]));
        Assert.True(ActivityCriteriaRules.IsValid([new("passFail", null)]));
        Assert.True(ActivityCriteriaRules.IsValid([new("modules", null)]));
        Assert.True(ActivityCriteriaRules.IsValid([new("minimumGrade", 100)]));
        Assert.True(ActivityCriteriaRules.IsValid([]));
    }

    [Fact]
    public void RejectsMultipleAndExcessPrecision()
    {
        Assert.False(ActivityCriteriaRules.IsValid([new("attendance", null), new("modules", null)]));
        Assert.False(ActivityCriteriaRules.IsValid([new("minimumGrade", 70.001m)]));
        Assert.True(ActivityCriteriaRules.IsValid([new("minimumGrade", 70.01m)]));
    }

    [Fact]
    public void ValidatesRequiredCriterionByContext()
    {
        Assert.False(ActivityCriteriaRules.IsValidForActivity(null));
        Assert.False(ActivityCriteriaRules.IsValidForModule(null));
        Assert.False(ActivityCriteriaRules.IsValidForModule(new("modules", null)));
        Assert.True(ActivityCriteriaRules.IsValidForActivity(new("modules", null)));
        Assert.True(ActivityCriteriaRules.IsValidForModule(new("passFail", null)));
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
