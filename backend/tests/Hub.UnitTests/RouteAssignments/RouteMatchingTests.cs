using Hub.Business.RouteAssignments;
using Xunit;

namespace Hub.UnitTests.RouteAssignments;

public sealed class RouteMatchingTests
{
    private static readonly Guid Student = Guid.Parse("10000000-0000-0000-0000-000000000001");
    private static readonly Guid Type = Guid.Parse("20000000-0000-0000-0000-000000000001");
    private static readonly Guid ConcreteActivity = Guid.Parse("30000000-0000-0000-0000-000000000001");
    private static readonly DateTimeOffset AssignedAt = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void MatchesConcreteFirstThenApprovedAndOldestIntoOrderedRequirements()
    {
        var concrete = Unit(ConcreteActivity);
        var earlyRequirement = Requirement(1);
        var laterRequirement = Requirement(2);
        var concreteAssignment = Candidate(ConcreteActivity, 1, approved: false);
        var olderNotApproved = Candidate(Guid.NewGuid(), 2, approved: false);
        var laterApproved = Candidate(Guid.NewGuid(), 3, approved: true);

        var result = Match([concrete], [laterRequirement, earlyRequirement],
            [olderNotApproved, laterApproved, concreteAssignment]);

        Assert.Equal(3, result.Units.Count);
        Assert.Equal(concreteAssignment.AssignmentId, result.Units[0].ActivityAssignmentId);
        Assert.Equal(earlyRequirement.UnitId, result.Units[1].UnitId);
        Assert.Equal(laterApproved.AssignmentId, result.Units[1].ActivityAssignmentId);
        Assert.Equal(laterRequirement.UnitId, result.Units[2].UnitId);
        Assert.Equal(olderNotApproved.AssignmentId, result.Units[2].ActivityAssignmentId);
        Assert.Equal(3, result.Units.Select(x => x.ActivityAssignmentId).Distinct().Count());
    }

    [Fact]
    public void UsesOldestRegardlessOfOtherStatesWhenNoneIsApproved()
    {
        var oldest = Candidate(Guid.NewGuid(), 1, approved: false);
        var newer = Candidate(Guid.NewGuid(), 2, approved: false);
        var result = Match([], [Requirement(1)], [newer, oldest]);
        Assert.Equal(oldest.AssignmentId, Assert.Single(result.Units).ActivityAssignmentId);
    }

    [Fact]
    public void SelectsOldestApprovedBeforeOlderUnapprovedCandidate()
    {
        var notApproved = Candidate(Guid.NewGuid(), 1, approved: false);
        var approvedOlder = Candidate(Guid.NewGuid(), 2, approved: true);
        var approvedNewer = Candidate(Guid.NewGuid(), 3, approved: true);
        var result = Match([], [Requirement(1)], [approvedNewer, notApproved, approvedOlder]);
        Assert.Equal(approvedOlder.AssignmentId, Assert.Single(result.Units).ActivityAssignmentId);
    }

    [Fact]
    public void BreaksEqualApprovalAndTimeTiesByCanonicalAssignmentId()
    {
        var first = Candidate(Guid.NewGuid(), 1, approved: true) with
        { AssignmentId = Guid.Parse("00000000-0000-0000-0000-000000000001") };
        var second = Candidate(Guid.NewGuid(), 1, approved: true) with
        { AssignmentId = Guid.Parse("00000000-0000-0000-0000-000000000002") };
        var result = Match([], [Requirement(1)], [second, first]);
        Assert.Equal(first.AssignmentId, Assert.Single(result.Units).ActivityAssignmentId);
    }

    [Fact]
    public void ExcludedActivityStaysOutOfConcreteAndAllCompatibleRequirements()
    {
        var candidate = Candidate(ConcreteActivity, 1, approved: true);
        var result = Match([Unit(ConcreteActivity)], [Requirement(1), Requirement(2)],
            [candidate], [ConcreteActivity]);
        Assert.All(result.Units, unit => Assert.Equal(RouteUnitDisposition.Pending, unit.Disposition));
        Assert.All(result.Units, unit => Assert.Null(unit.ActivityAssignmentId));
    }

    [Fact]
    public void ANewConcreteActivityIsProposedForCreationAndUnfilledRequirementRemainsPending()
    {
        var result = Match([Unit(ConcreteActivity)], [Requirement(1)], []);
        Assert.Equal(RouteUnitDisposition.Create, result.Units[0].Disposition);
        Assert.Equal(ConcreteActivity, result.Units[0].ActivityId);
        Assert.Equal(RouteUnitDisposition.Pending, result.Units[1].Disposition);
    }

    [Fact]
    public void HiddenExistingActivityCanFillRequirement()
    {
        var hidden = Candidate(Guid.NewGuid(), 1, approved: true) with { AvailableForSelection = false };
        var result = Match([], [Requirement(1)], [hidden]);
        Assert.Equal(hidden.AssignmentId, Assert.Single(result.Units).ActivityAssignmentId);
    }

    [Fact]
    public void HiddenConcreteBlocksEvenWhenHiddenCandidateCouldFillARequirement()
    {
        var hiddenCandidate = Candidate(Guid.NewGuid(), 1, approved: true) with { AvailableForSelection = false };
        var concrete = Unit(ConcreteActivity) with { AvailableForSelection = false };
        Assert.Equal("route_activity_hidden", Assert.Throws<RouteMatchingException>(() =>
            Match([concrete], [Requirement(1)], [hiddenCandidate])).Code);
    }

    [Theory]
    [InlineData(false, true, "route_activity_hidden")]
    [InlineData(true, false, "activity_configuration_invalid")]
    public void InvalidConcreteBlocksEvenWhenExcluded(bool visible, bool configured, string expected)
    {
        var concrete = Unit(ConcreteActivity) with { AvailableForSelection = visible, HasValidConfiguration = configured };
        var error = Assert.Throws<RouteMatchingException>(() => Match([concrete], [], [], [ConcreteActivity]));
        Assert.Equal(expected, error.Code);
    }

    [Fact]
    public void MissingApprovalFailsClosedOnlyWhenAnEligibleCandidateNeedsOrdering()
    {
        var noApproval = Candidate(Guid.NewGuid(), 1, approved: true) with { Approval = null };
        var error = Assert.Throws<RouteMatchingException>(() => Match([], [Requirement(1)], [noApproval]));
        Assert.Equal("approval_unavailable", error.Code);
        Assert.Equal(RouteUnitDisposition.Pending, Assert.Single(Match([], [Requirement(1)], []).Units).Disposition);
    }

    [Fact]
    public void ConcreteReuseDoesNotRequireAnApprovalSource()
    {
        var candidate = Candidate(ConcreteActivity, 1, approved: true) with { Approval = null };
        var result = Match([Unit(ConcreteActivity)], [], [candidate]);
        Assert.Equal(candidate.AssignmentId, Assert.Single(result.Units).ActivityAssignmentId);
        Assert.Empty(result.ApprovalRevisions);
    }

    [Fact]
    public void CapturesRevisionsOfAllCandidatesConsideredForOrdering()
    {
        var first = Candidate(Guid.NewGuid(), 1, approved: true) with { Approval = new(true, "rev-a") };
        var second = Candidate(Guid.NewGuid(), 2, approved: false) with { Approval = new(false, "rev-b") };
        var result = Match([], [Requirement(1)], [first, second]);
        Assert.Equal("rev-a", result.ApprovalRevisions[first.AssignmentId]);
        Assert.Equal("rev-b", result.ApprovalRevisions[second.AssignmentId]);
    }

    [Fact]
    public void RetiredAssignmentIsNotReusedOrCountedAsAnActiveDuplicate()
    {
        var active = Candidate(ConcreteActivity, 2, approved: true);
        var retired = active with { AssignmentId = Guid.NewGuid(), IsActive = false };
        var result = Match([Unit(ConcreteActivity)], [], [retired, active]);
        Assert.Equal(active.AssignmentId, Assert.Single(result.Units).ActivityAssignmentId);
    }

    [Fact]
    public void ConcreteReuseRejectsInconsistentType()
    {
        var candidate = Candidate(ConcreteActivity, 1, approved: true) with { TypeId = Guid.NewGuid() };
        Assert.Equal("activity_type_mismatch", Assert.Throws<RouteMatchingException>(
            () => Match([Unit(ConcreteActivity)], [], [candidate])).Code);
    }

    [Fact]
    public void RejectsCrossBusinessCandidatesAndDuplicateActiveAssignments()
    {
        var candidate = Candidate(Guid.NewGuid(), 1, approved: true);
        Assert.Equal("business_mismatch", Assert.Throws<RouteMatchingException>(
            () => Match([], [Requirement(1)], [candidate with { StudentId = Guid.NewGuid() }])).Code);
        var duplicate = candidate with { AssignmentId = Guid.NewGuid() };
        Assert.Equal("duplicate_active_assignment", Assert.Throws<RouteMatchingException>(
            () => Match([], [Requirement(1)], [candidate, duplicate])).Code);
    }

    [Fact]
    public void RejectsDuplicateConcreteActivitiesAndEmptyRoutes()
    {
        Assert.Equal("duplicate_route_activity", Assert.Throws<RouteMatchingException>(
            () => Match([Unit(ConcreteActivity), Unit(ConcreteActivity) with { Position = 2 }], [], [])).Code);
        Assert.Equal("empty_route", Assert.Throws<RouteMatchingException>(() => Match([], [], [])).Code);
    }

    private static ConcreteRouteUnit Unit(Guid activityId) => new(Guid.NewGuid(), activityId, Type, 1, true, true);
    private static RouteRequirementUnit Requirement(int position) => new(Guid.NewGuid(), Type, position);
    private static ExistingActivityCandidate Candidate(Guid activityId, int days, bool approved) =>
        new(Guid.NewGuid(), Student, activityId, Type, AssignedAt.AddDays(days), true, true,
            new ActivityApproval(approved, "revision-1"));

    private static RouteMatchResult Match(
        IReadOnlyList<ConcreteRouteUnit> concrete,
        IReadOnlyList<RouteRequirementUnit> requirements,
        IReadOnlyList<ExistingActivityCandidate> candidates,
        IReadOnlyCollection<Guid>? excluded = null) =>
        new RouteMatchingService().Match(new RouteMatchingInput(Student, concrete, requirements, candidates, excluded ?? []));
}
