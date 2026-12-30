using System.Text.Json;
using Hub.Business.Activities;
using Hub.Business.ActivityResults;
using Hub.Business.RouteAssignments;
using Xunit;

namespace Hub.UnitTests.ActivityResults;

public sealed class RouteTrackingResultPresenceTests
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    private static string Json<T>(T value) => JsonSerializer.Serialize(value, Options);
    private static JsonElement J<T>(T value) => JsonSerializer.SerializeToElement(value);

    [Fact]
    public void EmptyAndPartialResultsRemainDistinct()
    {
        var field = Guid.NewGuid();
        var criterion = Json(new[] { new ActivityCriterion("minimumGrade", 70) });
        var template = Json(new ActivityTemplateView(1, [], [], [new(field, "Detalle", "text", true)]));
        Assert.Equal(new RouteUnitResult("pending", false), RouteResultProjection.Project(criterion, template, false, null));
        var empty = new ActivityResultValues(null, [], [new(field, J("  "))]);
        Assert.Equal(new RouteUnitResult("pending", false), RouteResultProjection.Project(criterion, template, true, Json(empty)));
        var partial = new ActivityResultValues(null, [], [new(field, J("dato"))]);
        Assert.Equal(new RouteUnitResult("pending", true), RouteResultProjection.Project(criterion, template, true, Json(partial)));
        var passed = new ActivityResultValues(J(75), [], [new(field, null)]);
        Assert.Equal(new RouteUnitResult("passed", true), RouteResultProjection.Project(criterion, template, true, Json(passed)));
    }

    [Fact]
    public void ZeroAndFalseAreRecordedAndCanBeEvaluated()
    {
        var template = Json(new ActivityTemplateView(1, [], [], []));
        var grade = Json(new[] { new ActivityCriterion("minimumGrade", 70) });
        var attendance = Json(new[] { new ActivityCriterion("attendance", null) });
        Assert.Equal(new RouteUnitResult("failed", true), RouteResultProjection.Project(grade, template, true, Json(new ActivityResultValues(J(0), [], []))));
        Assert.Equal(new RouteUnitResult("failed", true), RouteResultProjection.Project(attendance, template, true, Json(new ActivityResultValues(J(false), [], []))));
    }

    [Fact]
    public void AFailedModuleCountsEvenWithAnotherModuleMissing()
    {
        var first = Guid.NewGuid(); var second = Guid.NewGuid();
        var criterion = Json(new[] { new ActivityCriterion("modules", null) });
        var template = Json(new ActivityTemplateView(1, [],
            [new(first, "Uno", new("passFail", null)), new(second, "Dos", new("attendance", null))], []));
        var values = new ActivityResultValues(null, [new(first, J(false)), new(second, null)], []);
        Assert.Equal(new RouteUnitResult("failed", true), RouteResultProjection.Project(criterion, template, true, Json(values)));
    }

    [Fact]
    public void InvalidSnapshotsAreUnavailableRatherThanEmpty()
    {
        Assert.Null(RouteResultProjection.Project("{}", "{}", true, "{}"));
    }
}
