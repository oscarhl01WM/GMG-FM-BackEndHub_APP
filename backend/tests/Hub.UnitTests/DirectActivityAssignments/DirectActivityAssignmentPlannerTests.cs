using Hub.Business.DirectActivityAssignments;
using Xunit;

namespace Hub.UnitTests.DirectActivityAssignments;

public sealed class DirectActivityAssignmentPlannerTests
{
    private readonly DirectActivityAssignmentPlanner planner = new();

    [Theory]
    [InlineData(true,"extra")]
    [InlineData(false,"without_route")]
    public void NewActivityCanRemainUnlinked(bool route,string relation)
    {
        var item = Assert.Single(planner.Plan(DirectTestData.State(route),[DirectTestData.Activity()]));
        Assert.Equal(relation,item.Relation); Assert.Null(item.Unit); Assert.Null(item.AssignmentId);
        Assert.Equal("create",item.Disposition);
    }

    [Fact]
    public void ConcreteMatchingPrecedesVisibleOrderForReservedSlots()
    {
        var a = DirectTestData.Activity(); var b = DirectTestData.Activity(a.Detail.TypeId);
        var concrete = DirectTestData.Concrete(b,2); var slot = DirectTestData.Requirement(a.Detail.TypeId);
        var state = DirectTestData.State() with { Units = [slot,concrete] };
        var items = planner.Plan(state,[a,b]);
        Assert.Equal(slot.UnitId,items[0].Unit!.UnitId);
        Assert.Equal(concrete.UnitId,items[1].Unit!.UnitId);
        Assert.Equal(new[]{a.Detail.Id,b.Detail.Id},items.Select(x=>x.ActivityId));
    }

    [Fact]
    public void VisibleOrderAndStoredPositionsDetermineCompetition()
    {
        var a = DirectTestData.Activity(); var b = DirectTestData.Activity(a.Detail.TypeId); var c = DirectTestData.Activity(a.Detail.TypeId);
        var first=DirectTestData.Requirement(a.Detail.TypeId,1); var second=DirectTestData.Requirement(a.Detail.TypeId,2);
        var state = DirectTestData.State() with { Units = [second,first] };
        var items = planner.Plan(state,[b,a,c]);
        Assert.Equal(first.UnitId,items[0].Unit!.UnitId); Assert.Equal(second.UnitId,items[1].Unit!.UnitId);
        Assert.Equal("extra",items[2].Relation);
        Assert.Equal(new[]{1,2,3},items.Select(x=>x.Position));
        Assert.Equal(b.Detail.Id,planner.Plan(state,[a,b,c])[1].ActivityId);
    }

    [Fact]
    public void ActiveExtraKeepsIdentityAndDoesNotTakeAnEmptyConcreteOrSlot()
    {
        var a=DirectTestData.Activity(); var id=Guid.NewGuid();
        var state=DirectTestData.State() with { Units=[DirectTestData.Concrete(a),DirectTestData.Requirement(a.Detail.TypeId,2)],
            Assignments=[new(id,a.Detail.Id,a.Detail.TypeId,null)] };
        var item=Assert.Single(planner.Plan(state,[a]));
        Assert.Equal("already_assigned",item.Disposition); Assert.Equal(id,item.AssignmentId);
        Assert.Null(item.Unit); Assert.Equal("extra",item.Relation);
    }

    [Fact]
    public void ExclusionPreventsBothConcreteAndSlotWithoutPreventingAssignment()
    {
        var a=DirectTestData.Activity(); var state=DirectTestData.State() with {
            Units=[DirectTestData.Concrete(a),DirectTestData.Requirement(a.Detail.TypeId,2)],Exclusions=new HashSet<Guid>{a.Detail.Id}};
        Assert.Equal("extra",Assert.Single(planner.Plan(state,[a])).Relation);
        Assert.Contains(a.Detail.Id,state.Exclusions);
    }

    [Fact]
    public void OccupiedUnitsAndOtherTypesAreNotAvailable()
    {
        var a=DirectTestData.Activity(); var slot=DirectTestData.Requirement(a.Detail.TypeId);
        var state=DirectTestData.State() with {Units=[slot,DirectTestData.Requirement(Guid.NewGuid(),2)],
            Assignments=[new(Guid.NewGuid(),Guid.NewGuid(),a.Detail.TypeId,slot.UnitId)]};
        Assert.Equal("extra",Assert.Single(planner.Plan(state,[a])).Relation);
    }

    [Fact]
    public void ExistingLinkIsPreservedAndNoRetiredIdentityIsInvented()
    {
        var a=DirectTestData.Activity(); var concrete=DirectTestData.Concrete(a); var assignment=Guid.NewGuid();
        var state=DirectTestData.State() with {Units=[concrete],Assignments=[new(assignment,a.Detail.Id,a.Detail.TypeId,concrete.UnitId)]};
        Assert.Equal(assignment,Assert.Single(planner.Plan(state,[a])).AssignmentId);
        Assert.Equal(concrete.UnitId,Assert.Single(planner.Plan(state,[a])).Unit!.UnitId);
        Assert.Null(Assert.Single(planner.Plan(state with {Assignments=[]},[a])).AssignmentId);
    }
}
