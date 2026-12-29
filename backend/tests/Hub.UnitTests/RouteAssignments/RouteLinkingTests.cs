using Hub.Business.RouteAssignments;
using Hub.Models.RouteAssignments;
using Xunit;

namespace Hub.UnitTests.RouteAssignments;

public sealed class RouteLinkingTests
{
    private static readonly Guid Student = Guid.NewGuid();
    private static readonly Guid Actor = Guid.NewGuid();
    private static readonly Guid Activity = Guid.NewGuid();
    private static readonly Guid Type = Guid.NewGuid();
    private static readonly Guid Concrete = Guid.NewGuid();
    private static readonly Guid Requirement = Guid.NewGuid();

    [Fact]
    public void ManualLinkLiftsOnlyTheChosenExclusionAndKeepsTheInputUnchanged()
    {
        var state = State();
        var other = Guid.NewGuid();
        state = state with { Exclusions = [new(state.Assignment.Id, Activity, Actor, DateTimeOffset.UtcNow),
            new(state.Assignment.Id, other, Actor, DateTimeOffset.UtcNow)] };
        var candidate = Candidate();

        var result = new RouteLinkingService().LinkManually(state, Requirement, candidate);

        Assert.Equal(candidate.AssignmentId, Assert.Single(result.Links).ActivityAssignmentId);
        Assert.Equal(Requirement, Assert.Single(result.Links).UnitId);
        Assert.Equal(other, Assert.Single(result.Exclusions).ActivityId);
        Assert.Equal(2, state.Exclusions.Count);
        Assert.Empty(state.Links);
    }

    [Fact]
    public void UnlinkLeavesTheActivityActiveAndAddsExclusionForTheEntireRoute()
    {
        var state = State();
        var candidate = Candidate();
        var linked = new RouteLinkingService().LinkManually(state, Requirement, candidate);
        var now = DateTimeOffset.Parse("2026-01-01T14:00:00+02:00");

        var result = new RouteLinkingService().Unlink(linked, Requirement, candidate, Actor, now);

        Assert.Empty(result.Links);
        var exclusion = Assert.Single(result.Exclusions);
        Assert.Equal(Activity, exclusion.ActivityId);
        Assert.Equal(state.Assignment.Id, exclusion.RouteAssignmentId);
        Assert.Equal(Actor, exclusion.ActorId);
        Assert.Equal(now.ToUniversalTime(), exclusion.CreatedAtUtc);
        Assert.True(candidate.IsActive);
        Assert.Single(linked.Links);
    }

    [Fact]
    public void ApprovalChangesDoNotReplaceAnExistingManualLink()
    {
        var service = new RouteLinkingService();
        var candidate = Candidate() with { Approval = new(false, "revision-1") };
        var linked = service.LinkManually(State(), Requirement, candidate);
        var changedApproval = candidate with { Approval = new(true, "revision-2") };
        Assert.Equal(changedApproval.AssignmentId, Assert.Single(linked.Links).ActivityAssignmentId);
        Assert.Equal(Requirement, Assert.Single(linked.Links).UnitId);
        Assert.Empty(linked.Exclusions);
    }

    [Fact]
    public void ConcreteUnitAcceptsOnlyItsActivityAndRequirementOnlyItsType()
    {
        var state = State();
        var service = new RouteLinkingService();
        Assert.Equal("activity_incompatible", Assert.Throws<RouteLinkingException>(() =>
            service.LinkManually(state, Concrete, Candidate() with { ActivityId = Guid.NewGuid() })).Code);
        Assert.Equal("activity_incompatible", Assert.Throws<RouteLinkingException>(() =>
            service.LinkManually(state, Requirement, Candidate() with { TypeId = Guid.NewGuid() })).Code);
        Assert.Single(service.LinkManually(state, Concrete, Candidate()).Links);
    }

    [Fact]
    public void CannotLinkAnotherBusinessRetiredOrAlreadyLinkedActivity()
    {
        var state = State();
        var service = new RouteLinkingService();
        var candidate = Candidate();
        Assert.Equal("business_mismatch", Assert.Throws<RouteLinkingException>(() =>
            service.LinkManually(state, Requirement, candidate with { StudentId = Guid.NewGuid() })).Code);
        Assert.Equal("activity_inactive", Assert.Throws<RouteLinkingException>(() =>
            service.LinkManually(state, Requirement, candidate with { IsActive = false })).Code);
        var linked = service.LinkManually(state, Requirement, candidate);
        Assert.Equal("activity_already_linked", Assert.Throws<RouteLinkingException>(() =>
            service.LinkManually(linked, Concrete, candidate)).Code);
        Assert.Equal("unit_already_linked", Assert.Throws<RouteLinkingException>(() =>
            service.LinkManually(linked, Requirement, Candidate() with { ActivityId = Guid.NewGuid() })).Code);
    }

    [Fact]
    public void RejectsWrongVersionUnknownUnitAndStaleUnlink()
    {
        var state = State();
        var service = new RouteLinkingService();
        var candidate = Candidate();
        Assert.Equal("version_mismatch", Assert.Throws<RouteLinkingException>(() =>
            service.LinkManually(state with { Version = state.Version with { VersionId = Guid.NewGuid() } }, Concrete, candidate)).Code);
        Assert.Equal("unit_not_found", Assert.Throws<RouteLinkingException>(() =>
            service.LinkManually(state, Guid.NewGuid(), candidate)).Code);
        var linked = service.LinkManually(state, Concrete, candidate);
        Assert.Equal("link_changed", Assert.Throws<RouteLinkingException>(() =>
            service.Unlink(linked, Concrete, Candidate(), Actor, DateTimeOffset.UtcNow)).Code);
        Assert.Equal("activity_incompatible", Assert.Throws<RouteLinkingException>(() =>
            service.Unlink(linked, Concrete, candidate with { ActivityId = Guid.NewGuid() }, Actor, DateTimeOffset.UtcNow)).Code);
        state.Assignment.MarkHistorical();
        Assert.Equal("route_not_active", Assert.Throws<RouteLinkingException>(() =>
            service.LinkManually(state, Concrete, candidate)).Code);
    }

    [Fact]
    public void RejectsInconsistentStateBeforeChangingLinks()
    {
        var state = State();
        var candidate = Candidate();
        var foreignLink = new RouteUnitLink(Guid.NewGuid(), Concrete, RouteLinkKind.Activity, candidate.AssignmentId);
        var invalid = state with { Links = [foreignLink] };
        Assert.Equal("invalid_route_state", Assert.Throws<RouteLinkingException>(() =>
            new RouteLinkingService().LinkManually(invalid, Requirement, candidate)).Code);
        Assert.Single(invalid.Links);

        var foreignUnit = new RouteUnitLink(state.Assignment.Id, Guid.NewGuid(), RouteLinkKind.Activity, candidate.AssignmentId);
        invalid = state with { Links = [foreignUnit] };
        Assert.Equal("invalid_route_state", Assert.Throws<RouteLinkingException>(() =>
            new RouteLinkingService().LinkManually(invalid, Requirement, candidate)).Code);
    }

    [Fact]
    public void LinkAndExclusionRequireValidIdentityAndUnitKind()
    {
        Assert.Throws<ArgumentException>(() => new RouteUnitLink(Guid.Empty, Concrete, RouteLinkKind.Activity, Guid.NewGuid()));
        Assert.Throws<ArgumentException>(() => new RouteUnitLink(Guid.NewGuid(), Concrete, (RouteLinkKind)99, Guid.NewGuid()));
        Assert.Throws<ArgumentException>(() => new RouteActivityExclusion(Guid.NewGuid(), Activity, Guid.Empty, DateTimeOffset.UtcNow));
    }

    private static RouteLinkingState State()
    {
        var version = Guid.NewGuid();
        var assignment = new RouteAssignment(Guid.NewGuid(), Student, version, Actor, DateTimeOffset.UtcNow);
        var snapshot = new RouteVersionSnapshot(Guid.NewGuid(), version, 1, "Ruta", true, "revision",
            [new(Concrete, Activity, Type, 1, true, true, version)], [new(Requirement, Type, 1, version)]);
        return new(assignment, snapshot, [], []);
    }

    private static ExistingActivityCandidate Candidate() => new(Guid.NewGuid(), Student, Activity, Type,
        DateTimeOffset.UtcNow, true, false, null);
}
