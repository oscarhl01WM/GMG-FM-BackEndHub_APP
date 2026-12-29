using Hub.Business.RouteAssignments;
using Xunit;

namespace Hub.UnitTests.RouteAssignments;

public sealed class RouteConfirmationValidationTests
{
    private static readonly Guid Actor = Guid.NewGuid();
    private static readonly Guid Student = Guid.NewGuid();
    private static readonly Guid Version = Guid.NewGuid();
    private static readonly Guid Activity = Guid.NewGuid();
    private static readonly Guid Unit = Guid.NewGuid();
    private static readonly Guid Assignment = Guid.NewGuid();

    [Fact]
    public void EligibleUnchangedReviewCanBeAppliedAndReplacementRequiresConfirmation()
    {
        var reviewed = Draft();
        var validator = new RouteConfirmationValidator();
        Assert.Equal("ready", validator.Validate(new(Actor, reviewed, reviewed, true, null, false)).Code);
        Assert.Equal("replacement_not_confirmed", validator.Validate(new(Actor, reviewed, reviewed, true, Guid.NewGuid(), false)).Code);
        Assert.Equal("ready", validator.Validate(new(Actor, reviewed, reviewed, true, Guid.NewGuid(), true)).Code);
        Assert.Equal("already_assigned", validator.Validate(new(Actor, reviewed, reviewed, true, Version, true)).Code);
    }

    [Fact]
    public void RequiresTheReviewActorAndFreshAuthorization()
    {
        var reviewed = Draft();
        var validator = new RouteConfirmationValidator();
        Assert.Equal("permission_denied", validator.Validate(new(Guid.NewGuid(), reviewed, reviewed, true, null, false)).Code);
        Assert.Equal("permission_denied", validator.Validate(new(Actor, reviewed, reviewed, false, null, false)).Code);
        Assert.Equal("authorization_unavailable", validator.Validate(new(Actor, reviewed, reviewed, null, null, false)).Code);
    }

    [Fact]
    public void RejectsChangedRouteBusinessAssignmentsCatalogOrExclusions()
    {
        var reviewed = Draft();
        var validator = new RouteConfirmationValidator();
        Assert.Equal("route_changed", validator.Validate(new(Actor, reviewed, reviewed with { RouteRevision = "new" }, true, null, false)).Code);
        Assert.Equal("business_changed", validator.Validate(new(Actor, reviewed, reviewed with { BusinessRevision = "new" }, true, null, false)).Code);
        Assert.Equal("business_changed", validator.Validate(new(Actor, reviewed, reviewed with { AssignmentsRevision = "new" }, true, null, false)).Code);
        Assert.Equal("catalog_changed", validator.Validate(new(Actor, reviewed, reviewed with { CatalogRevisions = new Dictionary<Guid, string> { [Activity] = "new" } }, true, null, false)).Code);
        Assert.Equal("review_changed", validator.Validate(new(Actor, reviewed, reviewed with { ExcludedActivityIds = [Activity] }, true, null, false)).Code);
    }

    [Fact]
    public void RejectsReplacementOrManualChangesAfterTheRouteWasReviewed()
    {
        var assignment = Guid.NewGuid();
        var reviewed = Draft() with { HasReviewedRoute = true, ReviewedRouteAssignmentId = assignment, ReviewedRouteAssignmentRevision = "version-1" };
        var validator = new RouteConfirmationValidator();
        Assert.Equal("business_changed", validator.Validate(new(Actor, reviewed,
            reviewed with { ReviewedRouteAssignmentId = Guid.NewGuid() }, true, Guid.NewGuid(), true)).Code);
        Assert.Equal("business_changed", validator.Validate(new(Actor, reviewed,
            reviewed with { ReviewedRouteAssignmentRevision = "version-2" }, true, Guid.NewGuid(), true)).Code);
        Assert.Equal("business_changed", validator.Validate(new(Actor, reviewed,
            reviewed with { HasReviewedRoute = false }, true, Guid.NewGuid(), true)).Code);
    }

    [Fact]
    public void ApprovalChangeOnlyInvalidatesWhenTheRecomputedLinkChanges()
    {
        var reviewed = Draft();
        var validator = new RouteConfirmationValidator();
        var newApproval = reviewed.Match with { ApprovalRevisions = new Dictionary<Guid, string> { [Assignment] = "new" } };
        Assert.Equal("ready", validator.Validate(new(Actor, reviewed, reviewed with { Match = newApproval }, true, null, false)).Code);
        var changedLink = newApproval with { Units = [reviewed.Match.Units[0] with { ActivityAssignmentId = Guid.NewGuid() }] };
        Assert.Equal("business_changed", validator.Validate(new(Actor, reviewed, reviewed with { Match = changedLink }, true, null, false)).Code);
    }

    [Fact]
    public void RejectsUnrelatedOrIncompleteCurrentReviewWithoutLeakingItsData()
    {
        var reviewed = Draft();
        var validator = new RouteConfirmationValidator();
        Assert.Equal("review_unavailable", validator.Validate(new(Actor, reviewed, reviewed with { StudentId = Guid.NewGuid() }, true, null, false)).Code);
        Assert.Equal("review_unavailable", validator.Validate(new(Actor, reviewed, reviewed with { RouteVersionId = Guid.NewGuid() }, true, null, false)).Code);
        Assert.Equal("review_unavailable", validator.Validate(new(Actor, reviewed, reviewed with { RouteRevision = "" }, true, null, false)).Code);
        Assert.Equal("review_unavailable", validator.Validate(new(Actor, reviewed, reviewed with { Match = reviewed.Match with { Units = [] } }, true, null, false)).Code);
        Assert.Equal("review_unavailable", validator.Validate(new(Actor, reviewed, reviewed, true, Guid.Empty, false)).Code);
    }

    private static RoutePreviewDraft Draft() => new(Actor, Student, Version, "route", "business", "assignments",
        new Dictionary<Guid, string> { [Activity] = "catalog" },
        new RouteMatchResult([new(RouteUnitKind.Requirement, Unit, 1, Activity, Assignment, RouteUnitDisposition.Reuse)],
            new Dictionary<Guid, string> { [Assignment] = "approval" }), []);
}
