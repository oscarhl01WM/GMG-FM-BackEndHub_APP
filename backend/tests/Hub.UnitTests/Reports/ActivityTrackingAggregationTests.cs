using System.Text.Json;
using Hub.Business.Activities;
using Hub.Business.ActivityResults;
using Hub.Business.Reports;
using Xunit;

namespace Hub.UnitTests.Reports;

public sealed class ActivityTrackingAggregationTests
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    private static string Json<T>(T value) => JsonSerializer.Serialize(value, Options);
    private static ReportAssignmentSnapshot Assignment(Guid id, Guid business, Guid activity, Guid type, Guid? version,
        bool? passed = null) => new(id, business, activity, "Actividad", type, "Tipo", version,
            Json(new[] { new ActivityCriterion("passFail", null) }), Json(new ActivityTemplateView(1, [], [], [])),
            passed is null ? null : Json(new ActivityResultValues(JsonSerializer.SerializeToElement(passed.Value), [], [])));

    [Fact]
    public void CombinesVersionsByRouteIdentityAndUsesNewestIncludedName()
    {
        var route = Guid.NewGuid(); var oldVersion = Guid.NewGuid(); var newVersion = Guid.NewGuid();
        var activity = Guid.NewGuid(); var otherActivity = Guid.NewGuid(); var type = Guid.NewGuid(); var business = Guid.NewGuid();
        var first = Assignment(Guid.NewGuid(), business, activity, type, oldVersion, true);
        var second = Assignment(Guid.NewGuid(), business, activity, type, newVersion, false);
        var snapshot = new ActivityTrackingReportSnapshot(
            [new(oldVersion, route, 1, "Nombre anterior", false), new(newVersion, route, 2, "Nombre nuevo", true)],
            [new(oldVersion, activity, "Actividad", type, "Tipo"), new(newVersion, activity, "Actividad", type, "Tipo"),
             new(newVersion, otherActivity, "Sin asignaciones", type, "Tipo")], [first, second]);
        var result = ActivityTrackingReportAggregation.Build(snapshot);
        Assert.False(result.Partial);
        Assert.Equal(2, result.Rows.Count);
        var row = Assert.Single(result.Rows, x => x.ActivityId == activity);
        Assert.Equal(route, row.RouteId);
        Assert.Equal("Nombre nuevo", row.RouteName);
        Assert.Equal(2, row.Assigned);
        Assert.Equal(1, row.InProgress);
        Assert.Equal(1, row.Completed);
        var zero = Assert.Single(result.Rows, x => x.ActivityId == otherActivity);
        Assert.Equal(0, zero.Assigned);
    }

    [Fact]
    public void DirectAssignmentsAreSeparateAndRepeatedIdentityIsCountedOnce()
    {
        var business = Guid.NewGuid(); var activity = Guid.NewGuid(); var type = Guid.NewGuid();
        var item = Assignment(Guid.NewGuid(), business, activity, type, null, true);
        var result = ActivityTrackingReportAggregation.Build(new([], [], [item, item]));
        var row = Assert.Single(result.Rows);
        Assert.Null(row.RouteId);
        Assert.Equal("Sin ruta · directa", row.RouteName);
        Assert.Equal(1, row.Assigned);
        Assert.Equal(1, row.Completed);
    }

    [Fact]
    public void CorruptResultMarksPartialInsteadOfClaimingAConfirmedZero()
    {
        var item = Assignment(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null) with { ResultValues = "{}" };
        var result = ActivityTrackingReportAggregation.Build(new([], [], [item]));
        Assert.True(result.Partial);
    }
}
