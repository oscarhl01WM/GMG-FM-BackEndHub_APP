using Hub.Business.ActivityResults;
using Xunit;

namespace Hub.UnitTests.ActivityResults;

public sealed class ActivityAssignmentListTests
{
    [Fact]
    public void DirectAndRouteAssignmentsRetainDistinctIdsAndBusinessIdentity()
    {
        var student = Guid.NewGuid(); var activity = Guid.NewGuid();
        var direct = new AssignmentListSource(Guid.NewGuid(), student, activity, "Actividad", "Tipo", false, true, null, false);
        var route = new AssignmentListSource(Guid.NewGuid(), student, activity, "Actividad", "Tipo", true, true, "passed", true);
        var first = StudentActivityAssignmentProjection.Create(student, direct, true);
        var second = StudentActivityAssignmentProjection.Create(student, route, true);
        Assert.NotEqual(first.AssignmentId, second.AssignmentId);
        Assert.Equal("direct", first.Source);
        Assert.Equal("route", second.Source);
        Assert.True(first.CanEdit);
        Assert.True(second.IsComplete);
        Assert.Throws<InvalidOperationException>(() => StudentActivityAssignmentProjection.Create(Guid.NewGuid(), direct, true));
    }

    [Fact]
    public void RetiredAssignmentIsReadOnlyRegardlessOfBusinessMutationPermission()
    {
        var student = Guid.NewGuid();
        var retired = new AssignmentListSource(Guid.NewGuid(), student, Guid.NewGuid(), "Actividad", "Tipo", false, false, null, false);
        Assert.False(StudentActivityAssignmentProjection.Create(student, retired, true).CanEdit);
    }
}