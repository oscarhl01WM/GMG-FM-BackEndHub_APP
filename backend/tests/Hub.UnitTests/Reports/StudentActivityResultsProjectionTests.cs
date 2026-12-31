using System.Text.Json;
using Hub.Business.Activities;
using Hub.Business.ActivityResults;
using Hub.Business.Reports;
using Xunit;

namespace Hub.UnitTests.Reports;

public sealed class StudentActivityResultsProjectionTests
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    private static string Json<T>(T value) => JsonSerializer.Serialize(value, Options);
    private static JsonElement J<T>(T value) => JsonSerializer.SerializeToElement(value);

    [Fact]
    public void InvalidHistoricalPhoneRemainsReadableAndDoesNotCompleteActivity()
    {
        var field = Guid.NewGuid();
        var template = new ActivityTemplateView(1, [new(field, "Teléfono", "phoneNumber", true, true, null, null)], [], []);
        var values = new ActivityResultValues(J(true), [], [new(field, J("uio"))]);
        var result = StudentActivityResultsProjection.Project(Json(new[] { new ActivityCriterion("passFail", null) }), Json(template), true, Json(values));
        Assert.NotNull(result);
        Assert.Equal("uio", Assert.Single(result.Fields.Items).Value.Value);
        Assert.Equal("not_completed", result.ActivityCompletion.Value);
    }

    [Fact]
    public void ReadsFieldsBySnapshotIdentityAndDistinguishesMissingFromZero()
    {
        var field = Guid.NewGuid();
        var template = new ActivityTemplateView(1, [], [], [new(field, "Comentario", "text", true)]);
        var values = new ActivityResultValues(J(0), [], [new(field, J("  "))]);
        var result = StudentActivityResultsProjection.Project(Json(new[] { new ActivityCriterion("minimumGrade", 70) }),
            Json(template), true, Json(values));
        Assert.NotNull(result);
        Assert.Equal("0", result.Result.Value);
        Assert.Equal("missing", Assert.Single(result.Fields.Items).Value.State);
        Assert.Equal("failed", result.Criterion.Value);
    }

    [Fact]
    public void InvalidSnapshotAndInvalidSavedValuesAreNotMistakenForEmpty()
    {
        Assert.Null(StudentActivityResultsProjection.Project("[]", "{}", false, null));
        var template = new ActivityTemplateView(1, [], [], []);
        var criterion = Json(new[] { new ActivityCriterion("attendance", null) });
        Assert.Null(StudentActivityResultsProjection.Project(criterion, Json(template), true, "{}"));
        var absent = StudentActivityResultsProjection.Project(criterion, Json(template), false, null);
        Assert.NotNull(absent);
        Assert.Equal("missing", absent.Result.State);
        Assert.Equal("pending", absent.Criterion.Value);
    }
}
