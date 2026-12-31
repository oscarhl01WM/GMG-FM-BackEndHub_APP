using System.Text.Json;
using Hub.Business.Activities;
using Hub.Business.ActivityResults;
using Xunit;

namespace Hub.UnitTests.ActivityResults;

public sealed class ActivityEvaluationTests
{
    private static JsonElement J<T>(T value) => JsonSerializer.SerializeToElement(value);

    [Theory]
    [InlineData(0, true)]
    [InlineData(69.99, false)]
    [InlineData(70, true)]
    [InlineData(100, true)]
    public void GradeEvaluationUsesTheCapturedMinimum(decimal grade, bool passed)
    {
        var minimum = grade == 0 ? 0m : 70m;
        var result = ActivityResultEvaluator.EvaluateCriterion(new("minimumGrade", minimum), J(grade), [], new Dictionary<Guid, JsonElement>());
        Assert.Equal(passed ? "passed" : "failed", result);
    }

    [Theory]
    [InlineData(-0.01)]
    [InlineData(100.01)]
    [InlineData(70.001)]
    public void GradeOutsideRangeOrPrecisionIsRejected(decimal grade)
    {
        Assert.False(ActivityResultValueRules.IsValidGrade(J(grade)));
    }

    [Fact]
    public void PresenceDistinguishesEmptyFromFalseAndZero()
    {
        Assert.False(ActivityResultValueRules.IsPresent(null));
        Assert.False(ActivityResultValueRules.IsPresent(J("   ")));
        Assert.False(ActivityResultValueRules.IsPresent(J(Array.Empty<string>())));
        Assert.True(ActivityResultValueRules.IsPresent(J(false)));
        Assert.True(ActivityResultValueRules.IsPresent(J(0)));
        Assert.True(ActivityResultValueRules.IsPresent(J(" dato ")));
    }

    [Fact]
    public void TelephoneUsesTheTypeNameStoredInHistoricalSnapshots()
    {
        Assert.True(ActivityResultValueRules.IsValidFieldValue("phoneNumber", null, J("+50622222222"), null));
        Assert.False(ActivityResultValueRules.IsValidFieldValue("phoneNumber", null, J("+506 2222-2222"), null));
        Assert.False(ActivityResultValueRules.IsValidFieldValue("phoneNumber", null, J(123), null));
    }
    [Fact]
    public void HiddenSelectionMayBeRetainedButNotNewlySelected()
    {
        var options = new[] { new Hub.Business.ActivityTypes.ActivityOptionView("old", "Anterior", true),
            new Hub.Business.ActivityTypes.ActivityOptionView("new", "Nueva", false) };
        Assert.True(ActivityResultValueRules.IsValidFieldValue("select", options, J("old"), J("old")));
        Assert.False(ActivityResultValueRules.IsValidFieldValue("select", options, J("old"), null));
        Assert.True(ActivityResultValueRules.IsValidFieldValue("select", options, J("new"), null));
        Assert.False(ActivityResultValueRules.IsValidFieldValue("select", options, J("missing"), null));
    }

    [Fact]
    public void MultiSelectionRejectsDuplicatesAndNewHiddenValues()
    {
        var options = new[] { new Hub.Business.ActivityTypes.ActivityOptionView("old", "Anterior", true),
            new Hub.Business.ActivityTypes.ActivityOptionView("new", "Nueva", false) };
        Assert.True(ActivityResultValueRules.IsValidFieldValue("multiSelect", options, J(new[] { "old", "new" }), J(new[] { "old" })));
        Assert.False(ActivityResultValueRules.IsValidFieldValue("multiSelect", options, J(new[] { "old" }), null));
        Assert.False(ActivityResultValueRules.IsValidFieldValue("multiSelect", options, J(new[] { "new", "new" }), null));
        Assert.False(ActivityResultValueRules.IsValidFieldValue("text", null, J(1), null));
    }

    [Fact]
    public void CompletionRequiresPassedCriterionAndEveryRequiredField()
    {
        Assert.True(ActivityResultEvaluator.IsComplete("passed", [true, true]));
        Assert.False(ActivityResultEvaluator.IsComplete("passed", [true, false]));
        Assert.False(ActivityResultEvaluator.IsComplete("pending", [true]));
        Assert.False(ActivityResultEvaluator.IsComplete("failed", []));
    }

    [Fact]
    public void ModularFailurePrecedesMissingModules()
    {
        var first = Guid.NewGuid(); var second = Guid.NewGuid();
        ActivityModule[] modules = [new(first, "Uno", new("passFail", null)), new(second, "Dos", new("attendance", null))];
        var values = new Dictionary<Guid, JsonElement> { [first] = J(false) };
        Assert.Equal("failed", ActivityResultEvaluator.EvaluateCriterion(new("modules", null), null, modules, values));
        values[first] = J(true);
        Assert.Equal("in_progress", ActivityResultEvaluator.EvaluateCriterion(new("modules", null), null, modules, values));
        values[second] = J(true);
        Assert.Equal("passed", ActivityResultEvaluator.EvaluateCriterion(new("modules", null), null, modules, values));
    }
}
