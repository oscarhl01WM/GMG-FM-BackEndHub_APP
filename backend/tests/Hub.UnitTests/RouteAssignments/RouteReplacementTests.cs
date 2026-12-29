using Hub.Business.RouteAssignments;
using Hub.Models.RouteAssignments;
using Xunit;

namespace Hub.UnitTests.RouteAssignments;

public sealed class RouteReplacementTests
{
    private static readonly Guid Actor = Guid.NewGuid();
    private static readonly Guid Student = Guid.NewGuid();
    private static readonly Guid OldVersion = Guid.NewGuid();
    private static readonly Guid NewVersion = Guid.NewGuid();

    [Fact]
    public void ReplacementRequiresConfirmationAndLeavesExistingAssignmentUnchangedUntilCommit()
    {
        var previous = Assignment(OldVersion);
        var service = new RouteReplacementService();
        var denied = service.Prepare(Plan(OldVersion), previous, false, Guid.NewGuid(), DateTimeOffset.UtcNow);
        Assert.Equal("replacement_not_confirmed", denied.Code);
        Assert.Null(denied.NewAssignment);
        Assert.Equal(RouteAssignmentStatus.Active, previous.Status);
        var at = DateTimeOffset.UtcNow;
        var result = service.Prepare(Plan(OldVersion), previous, true, Guid.NewGuid(), at);
        Assert.Equal("ready", result.Code);
        Assert.Equal(RouteAssignmentStatus.Historical, result.HistoricalAssignment!.Status);
        Assert.Equal(previous.Id, result.HistoricalAssignment.Id);
        Assert.Equal(previous.CreatedByUserId, result.HistoricalAssignment.CreatedByUserId);
        Assert.Equal(previous.CreatedAtUtc, result.HistoricalAssignment.CreatedAtUtc);
        Assert.Equal(previous.Version, result.HistoricalAssignment.Version);
        Assert.Equal(RouteAssignmentStatus.Active, previous.Status);
        Assert.Equal(NewVersion, result.NewAssignment!.RouteVersionId);
        Assert.Equal(Student, result.NewAssignment.StudentId);
        Assert.Equal(Actor, result.NewAssignment.CreatedByUserId);
    }

    [Fact]
    public void SameVersionDoesNotCreateOrRetireAnything()
    {
        var previous = Assignment(NewVersion);
        var result = new RouteReplacementService().Prepare(Plan(NewVersion), previous, true, Guid.NewGuid(), DateTimeOffset.UtcNow);
        Assert.Equal("already_assigned", result.Code);
        Assert.Null(result.NewAssignment);
        Assert.Null(result.HistoricalAssignment);
        Assert.Equal(RouteAssignmentStatus.Active, previous.Status);
    }

    [Fact]
    public void RejectsChangedOrOtherBusinessAndAllowsFirstAssignment()
    {
        var service = new RouteReplacementService();
        var previous = Assignment(OldVersion);
        Assert.Equal("business_changed", service.Prepare(Plan(Guid.NewGuid()), previous, true, Guid.NewGuid(), DateTimeOffset.UtcNow).Code);
        var other = new RouteAssignment(Guid.NewGuid(), Guid.NewGuid(), OldVersion, Actor, DateTimeOffset.UtcNow);
        Assert.Equal("business_mismatch", service.Prepare(Plan(OldVersion), other, true, Guid.NewGuid(), DateTimeOffset.UtcNow).Code);
        var first = service.Prepare(Plan(null), null, false, Guid.NewGuid(), DateTimeOffset.UtcNow);
        Assert.Equal("ready", first.Code);
        Assert.Null(first.HistoricalAssignment);
        Assert.Equal(NewVersion, first.NewAssignment!.RouteVersionId);
        Assert.Equal("invalid_input", service.Prepare(Plan(OldVersion), previous, true, previous.Id, DateTimeOffset.UtcNow).Code);
        previous.MarkHistorical();
        Assert.Equal("route_not_active", service.Prepare(Plan(OldVersion), previous, true, Guid.NewGuid(), DateTimeOffset.UtcNow).Code);
    }

    [Fact]
    public void ReplacementPlanRetainsReuseAndDoesNotAlterExistingResultsOrOldExclusions()
    {
        var previous = Assignment(OldVersion);
        var activity = new ActivityAssignment(Guid.NewGuid(), Student, Guid.NewGuid(), Actor, DateTimeOffset.UtcNow, "criterio", "plantilla");
        var results = new Dictionary<Guid, int> { [activity.Id] = 95 };
        var oldExclusion = new RouteActivityExclusion(previous.Id, Guid.NewGuid(), Actor, DateTimeOffset.UtcNow);
        var newExclusion = Guid.NewGuid();
        var plan = Plan(OldVersion) with { Units = [new(RouteUnitKind.Activity, Guid.NewGuid(), 1, activity.ActivityId,
            activity.Id, RouteUnitDisposition.Reuse)], ExcludedActivityIds = [newExclusion] };
        var result = new RouteReplacementService().Prepare(plan, previous, true, Guid.NewGuid(), DateTimeOffset.UtcNow);
        Assert.Equal("ready", result.Code);
        Assert.Equal(activity.Id, Assert.Single(plan.Units).ActivityAssignmentId);
        Assert.Equal("criterio", activity.CriterionSnapshot);
        Assert.Equal(95, results[activity.Id]);
        Assert.Equal(previous.Id, oldExclusion.RouteAssignmentId);
        Assert.DoesNotContain(oldExclusion.ActivityId, plan.ExcludedActivityIds);
        Assert.Equal(newExclusion, Assert.Single(plan.ExcludedActivityIds));
    }

    private static RouteAssignment Assignment(Guid version) => new(Guid.NewGuid(), Student, version, Actor, DateTimeOffset.UtcNow, [1, 2]);
    private static RouteConfirmationPlan Plan(Guid? previous) => new(Actor, Student, NewVersion, previous, "route", "business", "assignments",
        new Dictionary<Guid, string>(), new Dictionary<Guid, string>(), [], []);
}
