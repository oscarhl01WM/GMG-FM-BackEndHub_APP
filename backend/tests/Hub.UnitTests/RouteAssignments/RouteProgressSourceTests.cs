using Hub.Business.RouteAssignments;
using Xunit;

namespace Hub.UnitTests.RouteAssignments;

public sealed class RouteProgressSourceTests
{
    [Fact]
    public void BuildsSeparateConcreteAndReservedUnitsWithoutCountingExtras()
    {
        var activity = Guid.NewGuid(); var type = Guid.NewGuid();
        var concrete = Guid.NewGuid(); var requirement = Guid.NewGuid();
        RouteProgressUnitDefinition[] units = [new(concrete, activity, null), new(requirement, null, type)];
        RouteProgressLink[] links = [new(concrete, Guid.NewGuid(), activity, type, true, new("passed", true))];
        var input = RouteProgressAssembler.Build(units, links);
        var result = RouteProgressCalculator.Calculate(input);
        Assert.Equal(new RouteProgressValue("available", 1, 2, 50), result.RouteProgress);
    }

    [Fact]
    public void DuplicateAssignmentCannotFillTwoUnits()
    {
        var assignment = Guid.NewGuid(); var type = Guid.NewGuid();
        var first = Guid.NewGuid(); var second = Guid.NewGuid();
        RouteProgressUnitDefinition[] units = [new(first, null, type), new(second, null, type)];
        RouteProgressLink[] links = [new(first, assignment, Guid.NewGuid(), type, true, new("passed", true)),
            new(second, assignment, Guid.NewGuid(), type, true, new("passed", true))];
        Assert.Equal("unavailable", RouteProgressAssembler.Build(units, links).Status);
    }

    [Fact]
    public void IncompatibleOrRetiredLinksDoNotBecomeApprovals()
    {
        var unit = Guid.NewGuid(); var type = Guid.NewGuid();
        RouteProgressUnitDefinition[] units = [new(unit, null, type)];
        var assignment = Guid.NewGuid();
        Assert.Equal("unavailable", RouteProgressAssembler.Build(units,
            [new(unit, assignment, Guid.NewGuid(), Guid.NewGuid(), true, new("passed", true))]).Status);
        Assert.Equal("unavailable", RouteProgressAssembler.Build(units,
            [new(unit, assignment, Guid.NewGuid(), type, false, new("passed", true))]).Status);
    }
}
