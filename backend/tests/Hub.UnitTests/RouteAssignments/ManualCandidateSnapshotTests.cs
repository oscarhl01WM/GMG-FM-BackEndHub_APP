using Hub.Business.RouteAssignments;
using Xunit;

namespace Hub.UnitTests.RouteAssignments;

public sealed class ManualCandidateSnapshotTests
{
    private static readonly Guid Actor = Guid.NewGuid();
    private static readonly Guid Route = Guid.NewGuid();
    private static readonly Guid Unit = Guid.NewGuid();

    [Fact]
    public void KeepsLabelsAndMembershipFixedAcrossPagesEvenIfInputChanges()
    {
        var items = new List<ManualRouteCandidateView> { Candidate("Opción 1"), Candidate("Opción 2") };
        var snapshot = new ManualCandidateSnapshot(Guid.NewGuid(), Actor, Route, Unit, "route-v1", "candidates-v1", items);
        items.Clear();
        var first = snapshot.GetPage(Actor, true, snapshot.Token, Route, Unit, "route-v1", "candidates-v1", 1, 1);
        var second = snapshot.GetPage(Actor, true, snapshot.Token, Route, Unit, "route-v1", "candidates-v1", 2, 1);
        Assert.Equal("Opción 1", Assert.Single(first.Items).PresentationLabel);
        Assert.Equal("Opción 2", Assert.Single(second.Items).PresentationLabel);
        Assert.Equal(2, first.NextPage);
        Assert.Null(second.NextPage);
    }

    [Fact]
    public void RequiresTheSameActorAuthorizationScopeAndRevisionsForEveryPage()
    {
        var snapshot = new ManualCandidateSnapshot(Guid.NewGuid(), Actor, Route, Unit, "route-v1", "candidates-v1", [Candidate(null)]);
        Assert.Equal("permission_denied", Assert.Throws<ManualRouteCandidateException>(() =>
            snapshot.GetPage(Guid.NewGuid(), true, snapshot.Token, Route, Unit, "route-v1", "candidates-v1", 1, 1)).Code);
        Assert.Equal("authorization_unavailable", Assert.Throws<ManualRouteCandidateException>(() =>
            snapshot.GetPage(Actor, null, snapshot.Token, Route, Unit, "route-v1", "candidates-v1", 1, 1)).Code);
        Assert.Equal("candidate_set_unavailable", Assert.Throws<ManualRouteCandidateException>(() =>
            snapshot.GetPage(Actor, true, Guid.NewGuid(), Route, Unit, "route-v1", "candidates-v1", 1, 1)).Code);
        Assert.Equal("candidate_set_changed", Assert.Throws<ManualRouteCandidateException>(() =>
            snapshot.GetPage(Actor, true, snapshot.Token, Route, Unit, "route-v2", "candidates-v1", 1, 1)).Code);
        Assert.Equal("candidate_set_changed", Assert.Throws<ManualRouteCandidateException>(() =>
            snapshot.GetPage(Actor, true, snapshot.Token, Route, Unit, "route-v1", "candidates-v2", 1, 1)).Code);
    }

    [Fact]
    public void EmptySnapshotIsValidButInvalidPaginationIsRejected()
    {
        var snapshot = new ManualCandidateSnapshot(Guid.NewGuid(), Actor, Route, Unit, "route", "candidates", []);
        Assert.Empty(snapshot.GetPage(Actor, true, snapshot.Token, Route, Unit, "route", "candidates", 1, 20).Items);
        Assert.Equal("invalid_input", Assert.Throws<ManualRouteCandidateException>(() =>
            snapshot.GetPage(Actor, true, snapshot.Token, Route, Unit, "route", "candidates", 0, 20)).Code);
    }

    [Fact]
    public void PaginatesExistingAndNewCandidatesEvenWhenOnlyNewCandidatesRemain()
    {
        var newItems = new[] { new ManualNewCandidateView(Guid.NewGuid(), "A", "Gira", null, "v1", null),
            new ManualNewCandidateView(Guid.NewGuid(), "B", "Gira", null, "v2", null) };
        var snapshot = new ManualCandidateSnapshot(Guid.NewGuid(), Actor, Route, Unit, "route", "candidates", [Candidate(null)], newItems);
        var first = snapshot.GetPage(Actor, true, snapshot.Token, Route, Unit, "route", "candidates", 1, 1);
        var second = snapshot.GetPage(Actor, true, snapshot.Token, Route, Unit, "route", "candidates", 2, 1);
        Assert.Single(first.Items);
        Assert.Single(first.NewActivities);
        Assert.Equal(2, first.NextPage);
        Assert.Empty(second.Items);
        Assert.Single(second.NewActivities);
        Assert.Null(second.NextPage);
    }

    private static ManualRouteCandidateView Candidate(string? label) => new(Guid.NewGuid(), "Excel", "Curso", null, false, label);
}
