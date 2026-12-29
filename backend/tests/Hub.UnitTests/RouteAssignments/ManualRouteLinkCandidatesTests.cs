using Hub.Business.RouteAssignments;
using Hub.Models.RouteAssignments;
using Xunit;

namespace Hub.UnitTests.RouteAssignments;

public sealed class ManualRouteLinkCandidatesTests
{
    private static readonly Guid Actor = Guid.NewGuid();
    private static readonly Guid Student = Guid.NewGuid();
    private static readonly Guid Activity = Guid.NewGuid();
    private static readonly Guid Type = Guid.NewGuid();
    private static readonly Guid Unit = Guid.NewGuid();

    [Fact]
    public void IncludesHiddenAndExcludedCompatibleActivitiesWithoutRequiringApproval()
    {
        var state = State();
        var candidate = Candidate(Activity) with { Assignment = Candidate(Activity).Assignment with { AvailableForSelection = false, Approval = null } };
        state = state with { Exclusions = [new(state.Assignment.Id, Activity, Actor, DateTimeOffset.UtcNow)] };
        var result = new ManualRouteLinkCandidatePolicy().Find(Actor, true, state, Unit, [candidate]);
        var item = Assert.Single(result);
        Assert.Equal(candidate.Assignment.AssignmentId, item.ActivityAssignmentId);
        Assert.True(item.IsExcluded);
    }

    [Fact]
    public void RejectsOtherBusinessOrUnresolvedAuthorizationWithoutReturningCandidates()
    {
        var policy = new ManualRouteLinkCandidatePolicy();
        var state = State();
        var candidate = Candidate(Activity);
        Assert.Equal("authorization_unavailable", Assert.Throws<ManualRouteCandidateException>(() => policy.Find(Actor, null, state, Unit, [candidate])).Code);
        Assert.Equal("permission_denied", Assert.Throws<ManualRouteCandidateException>(() => policy.Find(Actor, false, state, Unit, [candidate])).Code);
        Assert.Equal("business_mismatch", Assert.Throws<ManualRouteCandidateException>(() =>
            policy.Find(Actor, true, state, Unit, [candidate with { Assignment = candidate.Assignment with { StudentId = Guid.NewGuid() } }])).Code);
    }

    [Fact]
    public void ExcludesRetiredAlreadyLinkedAndWrongTypeAndRejectsOccupiedUnit()
    {
        var state = State();
        var candidate = Candidate(Activity);
        var linked = Candidate(Guid.NewGuid());
        var retired = Candidate(Guid.NewGuid());
        var wrongType = Candidate(Guid.NewGuid());
        var otherUnit = state.Version.Requirements[1].UnitId;
        state = state with { Links = [new(state.Assignment.Id, otherUnit, RouteLinkKind.Requirement, linked.Assignment.AssignmentId)] };
        var result = new ManualRouteLinkCandidatePolicy().Find(Actor, true, state, Unit, [candidate, linked,
            retired with { Assignment = retired.Assignment with { IsActive = false } },
            wrongType with { Assignment = wrongType.Assignment with { TypeId = Guid.NewGuid() } }]);
        Assert.Equal(candidate.Assignment.AssignmentId, Assert.Single(result).ActivityAssignmentId);
        Assert.Equal("unit_already_linked", Assert.Throws<ManualRouteCandidateException>(() =>
            new ManualRouteLinkCandidatePolicy().Find(Actor, true, state, otherUnit, [candidate])).Code);
    }

    [Fact]
    public void ConcreteUnitMatchesIdentityAndHomonymLabelsRemainStableAcrossOrder()
    {
        var first = Candidate(Guid.Parse("00000000-0000-0000-0000-000000000001"));
        var second = Candidate(Guid.Parse("00000000-0000-0000-0000-000000000002"));
        var policy = new ManualRouteLinkCandidatePolicy();
        var state = State();
        var initial = policy.Find(Actor, true, state, Unit, [second, first]);
        var reordered = policy.Find(Actor, true, state, Unit, [first, second]);
        Assert.Equal("Opción 1", initial.Single(x => x.ActivityAssignmentId == first.Assignment.AssignmentId).PresentationLabel);
        Assert.Equal("Opción 2", reordered.Single(x => x.ActivityAssignmentId == second.Assignment.AssignmentId).PresentationLabel);
        var concrete = Guid.NewGuid();
        state = state with { Version = state.Version with { Activities = [new(concrete, first.Assignment.ActivityId, Type, 1, true, true, state.Version.VersionId)] } };
        Assert.Equal(first.Assignment.AssignmentId, Assert.Single(policy.Find(Actor, true, state, concrete, [first, second])).ActivityAssignmentId);
    }

    [Fact]
    public void RejectsDuplicateActiveAssignmentsAndLinksToForeignUnits()
    {
        var policy = new ManualRouteLinkCandidatePolicy();
        var state = State();
        var first = Candidate(Activity);
        var duplicate = Candidate(Activity);
        Assert.Equal("duplicate_active_assignment", Assert.Throws<ManualRouteCandidateException>(() =>
            policy.Find(Actor, true, state, Unit, [first, duplicate])).Code);
        state = state with { Links = [new(state.Assignment.Id, Guid.NewGuid(), RouteLinkKind.Requirement, first.Assignment.AssignmentId)] };
        Assert.Equal("invalid_route_state", Assert.Throws<ManualRouteCandidateException>(() =>
            policy.Find(Actor, true, state, Unit, [first])).Code);
    }

    [Fact]
    public void KeepsActivitiesForPendingConcreteUnitsOutOfReservedSpaceCandidates()
    {
        var state = State();
        var candidate = Candidate(Activity);
        var concrete = Guid.NewGuid();
        state = state with { Version = state.Version with { Activities = [new(concrete, Activity, Type, 1, true, true, state.Version.VersionId)] } };
        var policy = new ManualRouteLinkCandidatePolicy();
        Assert.Empty(policy.Find(Actor, true, state, Unit, [candidate]));
        Assert.Single(policy.Find(Actor, true, state, concrete, [candidate]));
    }

    [Fact]
    public void OffersOnlyNewConfiguredVisibleActivitiesOfTheReservedTypeWithoutHistoryOrPendingConcreteUnit()
    {
        var state = State();
        var pending = Guid.NewGuid();
        state = state with { Version = state.Version with { Activities = [new(Guid.NewGuid(), pending, Type, 1, true, true, state.Version.VersionId)] } };
        var allowed = Guid.NewGuid();
        var prior = Guid.NewGuid();
        ManualNewCandidateInput Candidate(Guid id, Guid type, bool visible = true, bool configured = true) =>
            new(id, type, "Actividad", "Gira", null, "revision", visible, configured);
        var policy = new ManualRouteLinkCandidatePolicy();
        var result = policy.FindNew(Actor, true, state, Unit,
            [Candidate(allowed, Type), Candidate(prior, Type), Candidate(pending, Type), Candidate(Guid.NewGuid(), Guid.NewGuid()),
             Candidate(Guid.NewGuid(), Type, visible: false), Candidate(Guid.NewGuid(), Type, configured: false)], [prior]);
        Assert.Equal(allowed, Assert.Single(result).ActivityId);
        Assert.Empty(policy.FindNew(Actor, true, state, state.Version.Activities[0].UnitId, [Candidate(allowed, Type)], []));
        Assert.Equal("permission_denied", Assert.Throws<ManualRouteCandidateException>(() => policy.FindNew(Actor, false, state, Unit, [Candidate(allowed, Type)], [])).Code);
    }

    private static RouteLinkingState State()
    {
        var version = Guid.NewGuid();
        var assignment = new RouteAssignment(Guid.NewGuid(), Student, version, Actor, DateTimeOffset.UtcNow);
        return new(assignment, new RouteVersionSnapshot(Guid.NewGuid(), version, 1, "Ruta", true, "v", [],
            [new(Unit, Type, 1, version), new(Guid.NewGuid(), Type, 2, version)]), [], []);
    }
    private static ManualRouteCandidateInput Candidate(Guid activityId) => new(new(Guid.NewGuid(), Student, activityId, Type,
        DateTimeOffset.UtcNow, true, true, null), "Excel", "Curso", new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
}
