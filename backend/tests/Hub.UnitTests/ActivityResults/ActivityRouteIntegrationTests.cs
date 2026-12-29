using Hub.Api.Controllers;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Hub.UnitTests.ActivityResults;

public sealed class ActivityRouteIntegrationTests
{
    [Fact]
    public void ResultSummariesAndRetirementAssignmentsHaveDistinctRoutes()
    {
        var results = typeof(ActivityResultsController).GetMethod(nameof(ActivityResultsController.GetAssignments))!
            .GetCustomAttributes(typeof(HttpGetAttribute), false).Cast<HttpGetAttribute>().Single().Template;
        var retirement = typeof(ActivityAssignmentsController).GetMethod(nameof(ActivityAssignmentsController.List))!
            .GetCustomAttributes(typeof(HttpGetAttribute), false).Cast<HttpGetAttribute>().Single().Template;
        Assert.Equal("students/{studentId:guid}/activity-assignments/result-summaries", results);
        Assert.Equal("students/{studentId:guid}/activity-assignments", retirement);
        Assert.NotEqual(results, retirement);
    }
}
