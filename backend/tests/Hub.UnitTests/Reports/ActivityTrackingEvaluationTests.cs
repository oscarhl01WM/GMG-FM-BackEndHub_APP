using System.Text.Json;
using Hub.Business.Activities;
using Hub.Business.ActivityResults;
using Hub.Business.Reports;
using Xunit;

namespace Hub.UnitTests.Reports;

public sealed class ActivityTrackingEvaluationTests
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    private static string Json<T>(T value) => JsonSerializer.Serialize(value, Options);
    private static JsonElement J<T>(T value) => JsonSerializer.SerializeToElement(value);
    private static bool? Evaluate(ActivityCriterion criterion, ActivityTemplateView template, ActivityResultValues? values) =>
        ActivityTrackingReportEvaluation.Evaluate(Json(new[] { criterion }), Json(template), values is null ? null : Json(values));

    [Fact]
    public void ApprovedCriterionWithMissingRequiredFieldIsStillInProgress()
    {
        var field = Guid.NewGuid();
        var template = new ActivityTemplateView(1, [new(field, "Dato", "text", false, true, "dato", null)], [], []);
        Assert.False(Evaluate(new("minimumGrade", 70), template, new(J(90), [], [new(field, J(" "))])));
        Assert.True(Evaluate(new("minimumGrade", 70), template, new(J(90), [], [new(field, J("listo"))])));
    }

    [Theory]
    [InlineData(69, false)]
    [InlineData(70, true)]
    public void UsesTheMinimumCapturedOnTheAssignment(decimal grade, bool expected)
    {
        Assert.Equal(expected, Evaluate(new("minimumGrade", 70), new(1, [], [], []), new(J(grade), [], [])));
    }

    [Fact]
    public void MissingResultIsInProgressButMalformedDataIsUnavailable()
    {
        Assert.False(Evaluate(new("passFail", null), new(1, [], [], []), null));
        Assert.Null(ActivityTrackingReportEvaluation.Evaluate("[]", "{}", null));
        Assert.Null(ActivityTrackingReportEvaluation.Evaluate(Json(new[] { new ActivityCriterion("passFail", null) }),
            Json(new ActivityTemplateView(1, [], [], [])), "{}"));
    }
}
