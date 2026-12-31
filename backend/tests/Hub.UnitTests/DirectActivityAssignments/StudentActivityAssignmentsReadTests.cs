using Hub.Business.DirectActivityAssignments;
using Hub.Business.RouteAssignments;
using Xunit;

namespace Hub.UnitTests.DirectActivityAssignments;

public sealed class StudentActivityAssignmentsReadTests
{
    [Fact]
    public void CapacityExistsWithNoRouteOrActivitiesAndDefaultsClosedForOldConsumers()
    {
        Assert.False(new StudentActivityAssignmentsResult("ok").CanAssignActivities);
        var result = new StudentActivityAssignmentsResult("ok",[],[],null,true);
        Assert.True(result.CanAssignActivities);
        Assert.Empty(result.Assignments!);
        Assert.Null(result.CurrentRoute);
    }

    [Theory]
    [InlineData(true,true,true,"route")]
    [InlineData(true,true,false,"extra")]
    [InlineData(true,false,false,"without_route")]
    [InlineData(false,true,false,null)]
    public void ClassifiesOnlyVerifiedCurrentRelation(bool active,bool route,bool link,string? expected) =>
        Assert.Equal(expected,DirectAssignmentRelations.Classify(active,route,link));

    [Fact]
    public void IncoherentLinkIsNotAnExtra() =>
        Assert.Throws<InvalidOperationException>(() => DirectAssignmentRelations.Classify(true,false,true));
}
