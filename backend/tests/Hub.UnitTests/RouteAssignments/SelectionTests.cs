using Hub.Business.RouteAssignments;
using Xunit;

namespace Hub.UnitTests.RouteAssignments;

public sealed class SelectionTests
{
    private static readonly Guid Actor = Guid.NewGuid();
    private static readonly Guid First = Guid.NewGuid();
    private static readonly Guid Second = Guid.NewGuid();
    private static readonly Guid Third = Guid.NewGuid();

    [Fact]
    public async Task FilteredSelectionIncludesAllResultsAndPreservesManualSelectionAcrossFilterChanges()
    {
        var source = new Source { Filtered = [Second, Third] };
        var service = new RouteAssignmentSelectionService(source, new Store());
        var first = await service.CreateAsync(Actor, [First], CancellationToken.None);
        var filter = new RouteSelectionFilter("ana", "Contabilidad", "Coordinación Norte");
        var selected = await service.UpdateAsync(Actor, first.Id, first.Revision, RouteSelectionChange.AddFiltered, [], filter, CancellationToken.None);
        Assert.Equal(new[] { First, Second, Third }.Order(), selected.SelectedIds.Order());
        Assert.Equal(filter, source.LastFilter);
        source.Filtered = [Second, Third];
        var removed = await service.UpdateAsync(Actor, selected.Id, selected.Revision, RouteSelectionChange.RemoveFiltered, [], filter, CancellationToken.None);
        Assert.Equal(First, Assert.Single(removed.SelectedIds));
    }

    [Fact]
    public async Task IndividualDeselectionExcludesFilteredBusinessAndExplicitReselectionRestoresIt()
    {
        var source = new Source { Filtered = [First, Second] };
        var service = new RouteAssignmentSelectionService(source, new Store());
        var initial = await service.CreateAsync(Actor, [], CancellationToken.None);
        var selected = await service.UpdateAsync(Actor, initial.Id, initial.Revision, RouteSelectionChange.AddFiltered, [], new(null, null, null), CancellationToken.None);
        var excluded = await service.UpdateAsync(Actor, selected.Id, selected.Revision, RouteSelectionChange.Deselect, [First], null, CancellationToken.None);
        Assert.Equal(Second, Assert.Single(excluded.SelectedIds));
        var restored = await service.UpdateAsync(Actor, excluded.Id, excluded.Revision, RouteSelectionChange.Select, [First], null, CancellationToken.None);
        Assert.Equal(2, restored.SelectedIds.Count);
    }

    [Fact]
    public async Task RejectsAnotherActorStaleRevisionAndIneligibleManualBusinesses()
    {
        var source = new Source { AllowManual = false };
        var service = new RouteAssignmentSelectionService(source, new Store());
        var initial = await service.CreateAsync(Actor, [], CancellationToken.None);
        Assert.Equal("selection_unavailable", (await Assert.ThrowsAsync<RouteSelectionException>(() =>
            service.UpdateAsync(Guid.NewGuid(), initial.Id, initial.Revision, RouteSelectionChange.Deselect, [First], null, CancellationToken.None))).Code);
        Assert.Equal("selection_changed", (await Assert.ThrowsAsync<RouteSelectionException>(() =>
            service.UpdateAsync(Actor, initial.Id, Guid.NewGuid(), RouteSelectionChange.Deselect, [First], null, CancellationToken.None))).Code);
        Assert.Equal("selection_ineligible", (await Assert.ThrowsAsync<RouteSelectionException>(() =>
            service.UpdateAsync(Actor, initial.Id, initial.Revision, RouteSelectionChange.Select, [First], null, CancellationToken.None))).Code);
    }

    [Fact]
    public async Task SourceFailureIsSanitizedAndDoesNotOverwriteSelection()
    {
        var source = new Source { ThrowOnFilter = true };
        var service = new RouteAssignmentSelectionService(source, new Store());
        var initial = await service.CreateAsync(Actor, [First], CancellationToken.None);
        var error = await Assert.ThrowsAsync<RouteSelectionException>(() =>
            service.UpdateAsync(Actor, initial.Id, initial.Revision, RouteSelectionChange.AddFiltered, [], new(null, null, null), CancellationToken.None));
        Assert.Equal("selection_source_unavailable", error.Code);
        Assert.DoesNotContain("sensitive", error.Message);
        Assert.Equal(First, Assert.Single(initial.SelectedIds));
    }

    [Fact]
    public async Task ConcurrentUpdateIsRejectedAndTheResolvedSetIsCopied()
    {
        var results = new List<Guid> { First, Second };
        var source = new Source { Filtered = results };
        var store = new Store();
        var service = new RouteAssignmentSelectionService(source, store);
        var initial = await service.CreateAsync(Actor, [], CancellationToken.None);
        var selected = await service.UpdateAsync(Actor, initial.Id, initial.Revision, RouteSelectionChange.AddFiltered, [], new(null, null, null), CancellationToken.None);
        results.Clear();
        Assert.Equal(2, selected.SelectedIds.Count);
        store.ForceConflict = true;
        var error = await Assert.ThrowsAsync<RouteSelectionException>(() => service.UpdateAsync(Actor, selected.Id,
            selected.Revision, RouteSelectionChange.Deselect, [First], null, CancellationToken.None));
        Assert.Equal("selection_changed", error.Code);
        Assert.Equal(2, selected.SelectedIds.Count);
    }

    [Fact]
    public void SnapshotRejectsMissingIdentitiesAndContradictoryManualExclusion()
    {
        Assert.Throws<ArgumentException>(() => new RouteSelectionSnapshot(Guid.Empty, Actor, Guid.NewGuid(), [], [], []));
        Assert.Throws<ArgumentException>(() => new RouteSelectionSnapshot(Guid.NewGuid(), Actor, Guid.NewGuid(), [First], [], [First]));
        Assert.Throws<ArgumentException>(() => new RouteSelectionSnapshot(Guid.NewGuid(), Actor, Guid.NewGuid(), [], [Guid.Empty], []));
    }

    private sealed class Source : IRouteSelectionSource
    {
        public IReadOnlyList<Guid> Filtered { get; set; } = [];
        public bool AllowManual { get; init; } = true;
        public bool ThrowOnFilter { get; init; }
        public RouteSelectionFilter? LastFilter { get; private set; }
        public Task<IReadOnlyList<Guid>> FindAllFilteredAsync(Guid actorId, RouteSelectionFilter filter, CancellationToken token)
        { Assert.Equal(Actor, actorId); if (ThrowOnFilter) throw new InvalidOperationException("sensitive"); LastFilter = filter; return Task.FromResult(Filtered); }
        public Task<IReadOnlyList<Guid>> FindEligibleAsync(Guid actorId, IReadOnlyCollection<Guid> ids, CancellationToken token) =>
            Task.FromResult<IReadOnlyList<Guid>>(AllowManual ? ids.ToArray() : []);
    }

    private sealed class Store : IRouteSelectionStore
    {
        private RouteSelectionSnapshot? saved;
        public bool ForceConflict { get; set; }
        public Task<RouteSelectionSnapshot?> FindForActorAsync(Guid actorId, Guid selectionId, CancellationToken token) =>
            Task.FromResult(saved?.ActorId == actorId && saved.Id == selectionId ? saved : null);
        public Task<bool> CreateAsync(RouteSelectionSnapshot value, CancellationToken token) { saved = value; return Task.FromResult(true); }
        public Task<bool> ReplaceAsync(RouteSelectionSnapshot value, Guid expectedRevision, CancellationToken token)
        {
            if (ForceConflict || saved?.Revision != expectedRevision) return Task.FromResult(false);
            saved = value;
            return Task.FromResult(true);
        }
    }
}
