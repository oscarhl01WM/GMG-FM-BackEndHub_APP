using System.Text.Json;
using Hub.Business.Activities;
using Hub.Business.ActivityResults;
using Hub.Business.ActivityTracking;
using Hub.Business.ActivityTypes;
using Xunit;

namespace Hub.UnitTests.ActivityTracking;

public sealed class ActivityTrackingResultsProjectionTests
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    private static JsonElement J<T>(T value) => JsonSerializer.SerializeToElement(value);
    private static string Json<T>(T value) => JsonSerializer.Serialize(value, Options);
    private static ActivityTemplateView EmptyTemplate() => new(1, [], [], []);
    private static TrackingResultProjection? Project(ActivityCriterion criterion, ActivityTemplateView template,
        ActivityResultValues? values = null, bool exists = true) => ActivityTrackingResultsProjection.Project(
            Json(new[] { criterion }), Json(template), exists, values is null ? null : Json(values));

    [Theory]
    [InlineData(0, "failed", "0")]
    [InlineData(70, "approved", "70")]
    [InlineData(85.5, "approved", "85.5")]
    public void UsesSavedGradeAndSnapshotCriterion(decimal grade, string state, string display)
    {
        var projected = Project(new("minimumGrade", 70), EmptyTemplate(), new(J(grade), [], []));
        Assert.NotNull(projected);
        Assert.Equal(state, projected.Evaluation.ActivityState.Value);
        Assert.Equal(display, projected.Evaluation.Result.Display);
    }

    [Theory]
    [InlineData("attendance", true, "approved", "Asistió")]
    [InlineData("attendance", false, "failed", "No asistió")]
    [InlineData("passFail", true, "approved", "Aprobado")]
    [InlineData("passFail", false, "failed", "Reprobado")]
    public void PresentsBooleanCriteriaAccordingToTheirKind(string kind, bool value, string state, string display)
    {
        var projected = Project(new(kind, null), EmptyTemplate(), new(J(value), [], []));
        Assert.NotNull(projected);
        Assert.Equal(state, projected.Evaluation.ActivityState.Value);
        Assert.Equal(display, projected.Evaluation.Result.Display);
    }

    [Fact]
    public void MissingResultIsPendingButMalformedPersistedResultIsUnavailable()
    {
        var absent = Project(new("minimumGrade", 70), EmptyTemplate(), exists: false);
        Assert.NotNull(absent);
        Assert.Equal("pending", absent.Evaluation.ActivityState.Value);
        Assert.Equal("missing", absent.Evaluation.Result.State);
        Assert.Null(Project(new("minimumGrade", 70), EmptyTemplate()));
        Assert.Null(ActivityTrackingResultsProjection.Project("[]", "{}", false, null));
    }

    [Fact]
    public void CountsApprovedModulesWithoutMistakingMissingForFailed()
    {
        var first = Guid.NewGuid(); var second = Guid.NewGuid();
        var template = new ActivityTemplateView(1, [], [new(first, "Uno", new("passFail", null)),
            new(second, "Dos", new("minimumGrade", 70))], []);
        var values = new ActivityResultValues(null, [new(first, J(true)), new(second, null)], []);
        var projected = Project(new("modules", null), template, values);
        Assert.NotNull(projected);
        Assert.Equal("in_progress", projected.Evaluation.ActivityState.Value);
        Assert.Equal("1 de 2 módulos aprobados", projected.Evaluation.Result.Display);
    }

    [Fact]
    public void EvaluatesSavedResultsWithHistoricalHiddenOptions()
    {
        var selection = Guid.NewGuid(); var local = Guid.NewGuid(); var missing = Guid.NewGuid();
        var template = new ActivityTemplateView(1,
            [new(selection, "Opciones", "multiSelect", false, false, "opciones", [new("a", "Primera", false), new("b", "Segunda", true)])],
            [], [new(local, "Comentarios", "text", false), new(missing, "Vacío", "text", false)]);
        var values = new ActivityResultValues(J(true), [],
            [new(selection, J(new[] { "b", "a" })), new(local, J("permiso recibido")), new(missing, J("  "))]);
        var projected = Project(new("attendance", null), template, values);
        Assert.NotNull(projected);
        Assert.Equal("approved", projected.Evaluation.ActivityState.Value);
        Assert.Equal("Asistió", projected.Evaluation.Result.Display);
        Assert.Equal("Segunda, Primera", projected.Fields[selection].Display);
        Assert.Equal("permiso recibido", projected.Fields[local].Display);
        Assert.Equal("missing", projected.Fields[missing].State);
    }

    [Theory]
    [InlineData(0d, "0")]
    [InlineData(-12.5d, "-12.5")]
    [InlineData(123456.75d, "123456.75")]
    public void ProjectsNumericSpecialFieldsWithoutHidingTheActivity(double number, string display)
    {
        var field = Guid.NewGuid();
        var template = new ActivityTemplateView(1,
            [new(field, "Cantidad", "number", false, true, "cantidad", null)], [], []);
        var values = new ActivityResultValues(J(85), [], [new(field, J(number))]);

        var projected = Project(new("minimumGrade", 70), template, values);

        Assert.NotNull(projected);
        Assert.Equal("approved", projected.Evaluation.ActivityState.Value);
        Assert.Equal("85", projected.Evaluation.Result.Display);
        Assert.Equal("available", projected.Fields[field].State);
        Assert.Equal(display, projected.Fields[field].Display);
    }
}
