using Hub.Business.RouteAssignments;
using Xunit;

namespace Hub.UnitTests.RouteAssignments;

public sealed class RouteAssignmentContractTests
{
    [Fact]
    public void RouteSnapshotOwnsBothListsEvenAfterWithExpression()
    {
        var activities = new List<ConcreteRouteUnit> { new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1, true, true) };
        var requirements = new List<RouteRequirementUnit> { new(Guid.NewGuid(), Guid.NewGuid(), 1) };
        var snapshot = new RouteVersionSnapshot(Guid.NewGuid(), Guid.NewGuid(), 1, "Ruta", true, "revision", activities, requirements);
        var copied = snapshot with { Activities = activities, Requirements = requirements };
        activities.Clear();
        requirements.Clear();
        Assert.Single(snapshot.Activities);
        Assert.Single(snapshot.Requirements);
        Assert.Single(copied.Activities);
        Assert.Single(copied.Requirements);
    }

    [Fact]
    public void MatchingResultOwnsUnitsAndApprovalRevisions()
    {
        var assignment = Guid.NewGuid();
        var units = new List<RouteUnitProposal> { new(RouteUnitKind.Requirement, Guid.NewGuid(), 1, Guid.NewGuid(), assignment, RouteUnitDisposition.Reuse) };
        var revisions = new Dictionary<Guid, string> { [assignment] = "revision" };
        var result = new RouteMatchResult(units, revisions);
        var copy = result with { Units = units, ApprovalRevisions = revisions };
        units.Clear();
        revisions.Clear();
        Assert.Single(result.Units);
        Assert.Equal("revision", result.ApprovalRevisions[assignment]);
        Assert.Single(copy.Units);
        Assert.Equal("revision", copy.ApprovalRevisions[assignment]);
    }

    [Fact]
    public void MatchingInputOwnsSelectionsAndCandidates()
    {
        var student = Guid.NewGuid();
        var activities = new List<ConcreteRouteUnit> { new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1, true, true) };
        var requirements = new List<RouteRequirementUnit> { new(Guid.NewGuid(), Guid.NewGuid(), 1) };
        var candidates = new List<ExistingActivityCandidate> { new(Guid.NewGuid(), student, Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow, true, true, null) };
        var exclusions = new List<Guid> { Guid.NewGuid() };
        var input = new RouteMatchingInput(student, activities, requirements, candidates, exclusions);
        var copy = input with { Activities = activities, Requirements = requirements, Candidates = candidates, ExcludedActivityIds = exclusions };
        activities.Clear(); requirements.Clear(); candidates.Clear(); exclusions.Clear();
        Assert.Single(input.Activities); Assert.Single(input.Requirements); Assert.Single(input.Candidates); Assert.Single(input.ExcludedActivityIds);
        Assert.Single(copy.Activities); Assert.Single(copy.Requirements); Assert.Single(copy.Candidates); Assert.Single(copy.ExcludedActivityIds);
    }

    [Fact]
    public void PreviewOwnsCatalogRevisionsAndExclusions()
    {
        var id = Guid.NewGuid();
        var revisions = new Dictionary<Guid, string> { [id] = "catalog" };
        var exclusions = new List<Guid> { id };
        var match = new RouteMatchResult([], new Dictionary<Guid, string>());
        var draft = new RoutePreviewDraft(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "route", "business", "assignments", revisions, match, exclusions);
        var copy = draft with { CatalogRevisions = revisions, ExcludedActivityIds = exclusions };
        revisions.Clear(); exclusions.Clear();
        Assert.Equal("catalog", draft.CatalogRevisions[id]); Assert.Single(draft.ExcludedActivityIds);
        Assert.Equal("catalog", copy.CatalogRevisions[id]); Assert.Single(copy.ExcludedActivityIds);
    }
}
