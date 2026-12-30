using Hub.Business.RouteAssignments;
using Xunit;

namespace Hub.UnitTests.RouteAssignments;

public sealed class RouteProgressCalculationTests
{
    [Fact]
    public void CountsApprovedUnitsAndKeepsPendingUnitsInTheDenominator()
    {
        var summary = RouteProgressCalculator.Calculate(new("available",
            [new("passed", true), null, new("failed", true)]));

        Assert.Equal(new RouteProgressValue("available", 1, 3, 33.33m), summary.RouteProgress);
        Assert.Equal("orange", summary.TrackingStatus);
    }

    [Fact]
    public void EmptyRouteIsUnavailableButMissingRouteIsZero()
    {
        var empty = RouteProgressCalculator.Calculate(new("available", []));
        Assert.Equal("unavailable", empty.RouteProgress.Status);
        Assert.Equal("unavailable", empty.TrackingStatus);
        var missing = RouteProgressCalculator.Calculate(new("no_route", []));
        Assert.Equal(new RouteProgressValue("no_route", null, null, 0), missing.RouteProgress);
        Assert.Equal("no_route", missing.TrackingStatus);
    }

    [Fact]
    public void UnavailableResultNeverBecomesZeroOrAbsence()
    {
        var summary = RouteProgressCalculator.Calculate(new("available", [new("pending", false, false)]));
        Assert.Equal("unavailable", summary.RouteProgress.Status);
        Assert.Equal("unavailable", summary.TrackingStatus);
    }

    [Fact]
    public void DistinguishesNoValuesFromPartialValuesWithoutAnEvaluation()
    {
        Assert.Equal("no_results", RouteProgressCalculator.Calculate(new("available", [null, new("pending", false)])).TrackingStatus);
        Assert.Equal("insufficient_results", RouteProgressCalculator.Calculate(new("available", [new("in_progress", true)])).TrackingStatus);
        Assert.Equal("red", RouteProgressCalculator.Calculate(new("available", [new("failed", true), new("pending", false)])).TrackingStatus);
    }

    [Theory]
    [InlineData(0, 10, "green")]
    [InlineData(1, 10, "green")]
    [InlineData(999, 10000, "green")]
    [InlineData(1001, 10000, "yellow")]
    [InlineData(2, 11, "yellow")]
    [InlineData(3, 10, "yellow")]
    [InlineData(2999, 10000, "yellow")]
    [InlineData(3001, 10000, "orange")]
    [InlineData(4, 10, "orange")]
    [InlineData(6, 10, "orange")]
    [InlineData(5999, 10000, "orange")]
    [InlineData(6001, 10000, "red")]
    [InlineData(7, 10, "red")]
    [InlineData(10, 10, "red")]
    public void UsesExactFailureThresholds(int failed, int evaluated, string expected)
    {
        var units = Enumerable.Range(0, evaluated)
            .Select(index => (RouteUnitResult?)new RouteUnitResult(index < failed ? "failed" : "passed", true)).ToArray();
        Assert.Equal(expected, RouteProgressCalculator.Calculate(new("available", units)).TrackingStatus);
    }

    [Fact]
    public void FiltersUsingUnroundedProportions()
    {
        var summary = RouteProgressCalculator.Calculate(new("available", [new("passed", true), null, null]));
        Assert.True(RouteProgressCalculator.MatchesProgress(summary.RouteProgress, 33.33m, 33.34m));
        Assert.False(RouteProgressCalculator.MatchesProgress(summary.RouteProgress, null, 33.33m));
        Assert.Null(RouteProgressCalculator.MatchesProgress(new("unavailable", null, null, null), 0, 100));
        Assert.True(RouteProgressCalculator.MatchesProgress(new("no_route", null, null, 0), 0, 0));
    }
}
