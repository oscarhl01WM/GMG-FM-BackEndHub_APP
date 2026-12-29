using Hub.Business.RouteAssignments;
using Xunit;

namespace Hub.UnitTests.RouteAssignments;

public sealed class RouteConfirmationPlanTests
{
    private static readonly Guid Actor = Guid.NewGuid();
    private static readonly Guid Student = Guid.NewGuid();
    private static readonly Guid Version = Guid.NewGuid();
    private static readonly Guid NewActivity = Guid.NewGuid();
    private static readonly Guid ReusedActivity = Guid.NewGuid();
    private static readonly Guid ExistingAssignment = Guid.NewGuid();
    private static readonly Guid Excluded = Guid.NewGuid();

    [Fact]
    public void BuildsChangesForNewReusedAndPendingUnitsAndPreservesExclusions()
    {
        var revisions = new Dictionary<Guid, string>(Draft().CatalogRevisions);
        var draft = Draft() with { CatalogRevisions = revisions };
        var result = new RouteConfirmationPlanBuilder(new RouteConfirmationValidator()).Build(new(Actor, draft, draft, true, null, false));
        Assert.Equal("ready", result.Code);
        var plan = Assert.IsType<RouteConfirmationPlan>(result.Plan);
        Assert.Equal(Student, plan.StudentId);
        Assert.Equal(Version, plan.RouteVersionId);
        Assert.Equal(NewActivity, Assert.Single(plan.Units, x => x.Disposition == RouteUnitDisposition.Create).ActivityId);
        Assert.Equal(ExistingAssignment, Assert.Single(plan.Units, x => x.Disposition == RouteUnitDisposition.Reuse).ActivityAssignmentId);
        Assert.Equal(2, plan.Units.Count(x => x.Disposition == RouteUnitDisposition.Pending));
        Assert.Equal(Excluded, Assert.Single(plan.ExcludedActivityIds));
        revisions[NewActivity] = "changed-after-plan";
        Assert.Equal("catalog", plan.CatalogRevisions[NewActivity]);
        Assert.Equal("route", plan.RouteRevision);
        Assert.Equal("assignments", plan.AssignmentsRevision);
    }

    [Fact]
    public void RefusesToBuildAnyMutationForDeniedAlreadyAssignedOrUnconfirmedReplacement()
    {
        var draft = Draft();
        var builder = new RouteConfirmationPlanBuilder(new RouteConfirmationValidator());
        foreach (var input in new[] { new RouteConfirmationValidationInput(Actor, draft, draft, false, null, false),
            new RouteConfirmationValidationInput(Actor, draft, draft, true, Version, false),
            new RouteConfirmationValidationInput(Actor, draft, draft, true, Guid.NewGuid(), false) })
            Assert.Null(builder.Build(input).Plan);
    }

    [Fact]
    public void RejectsDuplicateOrExcludedAssignmentAndInvalidUnitDispositions()
    {
        var draft = Draft();
        var builder = new RouteConfirmationPlanBuilder(new RouteConfirmationValidator());
        var duplicate = draft.Match.Units.Concat([draft.Match.Units[1] with { UnitId = Guid.NewGuid() }]).ToArray();
        AssertRejected(draft with { Match = draft.Match with { Units = duplicate } });
        var excluded = draft.Match.Units.ToArray();
        excluded[1] = excluded[1] with { ActivityId = Excluded };
        AssertRejected(draft with { Match = draft.Match with { Units = excluded } });
        var invalid = draft.Match.Units.ToArray();
        invalid[0] = invalid[0] with { ActivityAssignmentId = Guid.NewGuid() };
        AssertRejected(draft with { Match = draft.Match with { Units = invalid } });
        void AssertRejected(RoutePreviewDraft value) => Assert.Equal("review_unavailable", builder.Build(new(Actor, value, value, true, null, false)).Code);
    }

    private static RoutePreviewDraft Draft() => new(Actor, Student, Version, "route", "business", "assignments",
        new Dictionary<Guid, string> { [NewActivity] = "catalog", [Excluded] = "catalog-excluded" }, new RouteMatchResult([
            new(RouteUnitKind.Activity, Guid.NewGuid(), 1, NewActivity, null, RouteUnitDisposition.Create),
            new(RouteUnitKind.Requirement, Guid.NewGuid(), 1, ReusedActivity, ExistingAssignment, RouteUnitDisposition.Reuse),
            new(RouteUnitKind.Requirement, Guid.NewGuid(), 2, null, null, RouteUnitDisposition.Pending),
            new(RouteUnitKind.Activity, Guid.NewGuid(), 2, Excluded, null, RouteUnitDisposition.Pending),
        ], new Dictionary<Guid, string>()), [Excluded]);
}
