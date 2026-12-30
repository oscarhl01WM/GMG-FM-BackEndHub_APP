using System.Text.Json;
using Hub.Business.Activities;
using Hub.Business.ActivityResults;
using Hub.Business.ActivityTypes;
using Hub.Business.Reports;
using Xunit;

namespace Hub.UnitTests.Reports;

public sealed class StudentActivityResultsCompletionTests
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    private static string Json<T>(T value) => JsonSerializer.Serialize(value, Options);
    private static JsonElement J<T>(T value) => JsonSerializer.SerializeToElement(value);

    [Fact]
    public void ApprovedCriterionWithMissingRequiredFieldIsNotCompleted()
    {
        var field = Guid.NewGuid();
        var template = new ActivityTemplateView(1, [], [], [new(field, "Comentario", "text", true)]);
        var result = StudentActivityResultsProjection.Project(Json(new[] { new ActivityCriterion("minimumGrade", 70) }),
            Json(template), true, Json(new ActivityResultValues(J(80), [], [new(field, J("  "))])));
        Assert.NotNull(result);
        Assert.Equal("approved", result.Criterion.Value);
        Assert.Equal("incomplete", result.Capture.Value);
        Assert.Equal("not_completed", result.ActivityCompletion.Value);
    }

    [Fact]
    public void FailedCriterionWithCompleteCaptureRemainsFailed()
    {
        var result = StudentActivityResultsProjection.Project(Json(new[] { new ActivityCriterion("attendance", null) }),
            Json(new ActivityTemplateView(1, [], [], [])), true, Json(new ActivityResultValues(J(false), [], [])));
        Assert.NotNull(result);
        Assert.Equal("failed", result.Criterion.Value);
        Assert.Equal("complete", result.Capture.Value);
        Assert.Equal("not_completed", result.ActivityCompletion.Value);
        Assert.Equal("No asistió", result.Result.Value);
    }

    [Fact]
    public void EmptyRequiredMultiSelectIsIncompleteAndLabelsUseSnapshot()
    {
        var field = Guid.NewGuid();
        var template = new ActivityTemplateView(1,
            [new(field, "Opciones", "multiSelect", false, true, "opciones", [new("a", "Primera", false)])], [], []);
        var criterion = Json(new[] { new ActivityCriterion("passFail", null) });
        var empty = StudentActivityResultsProjection.Project(criterion, Json(template), true,
            Json(new ActivityResultValues(J(true), [], [new(field, J(Array.Empty<string>()))])));
        Assert.NotNull(empty);
        Assert.Equal("incomplete", empty.Capture.Value);
        Assert.Equal("missing", Assert.Single(empty.Fields.Items).Value.State);
        var completed = StudentActivityResultsProjection.Project(criterion, Json(template), true,
            Json(new ActivityResultValues(J(true), [], [new(field, J(new[] { "a" }))])));
        Assert.NotNull(completed);
        Assert.Equal("completed", completed.ActivityCompletion.Value);
        Assert.Equal("Primera", Assert.Single(completed.Fields.Items).Value.Value);
    }

    [Fact]
    public void ModularCriterionShowsEachModuleWithoutConvertingMissingToFailure()
    {
        var a = Guid.NewGuid(); var b = Guid.NewGuid();
        var template = new ActivityTemplateView(1, [],
            [new(a, "Uno", new("passFail", null)), new(b, "Dos", new("minimumGrade", 70))], []);
        var result = StudentActivityResultsProjection.Project(Json(new[] { new ActivityCriterion("modules", null) }),
            Json(template), true, Json(new ActivityResultValues(null, [new(a, J(true)), new(b, null)], [])));
        Assert.NotNull(result);
        Assert.Equal("in_progress", result.Criterion.Value);
        Assert.Equal("1 de 2 módulos aprobados", result.Result.Value);
        Assert.Equal("missing", result.Modules.Items[1].Result.State);
    }
}
