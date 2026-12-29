using Hub.Business.RouteAssignments;
using Hub.Business.Routes;
using Xunit;

namespace Hub.UnitTests.RouteAssignments;

public sealed class RouteVersionSourceTests
{
    [Fact]
    public async Task MapsTheSelectedVersionAndPreservesBothIndependentUnitOrders()
    {
        var routeId = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        var activityId = Guid.NewGuid();
        var typeId = Guid.NewGuid();
        var activityUnit = Guid.NewGuid();
        var requirementUnit = Guid.NewGuid();
        var view = new RouteVersionView(routeId, versionId, 3, "Ruta", true, null, Guid.NewGuid(),
            DateTimeOffset.UtcNow, "revision", [new(activityUnit, activityId, "Curso", typeId, false, 1, false)],
            [new(requirementUnit, typeId, "Curso", 1)]);
        var store = new RouteStore(view);

        var snapshot = await new RouteVersionSource(store).FindAsync(versionId, CancellationToken.None);

        Assert.NotNull(snapshot);
        Assert.Equal(versionId, store.QueriedVersionId);
        Assert.Equal(routeId, snapshot.RouteId);
        Assert.Equal(3, snapshot.VersionNumber);
        Assert.Equal("revision", snapshot.Version);
        var activity = Assert.Single(snapshot.Activities);
        Assert.Equal(activityUnit, activity.UnitId);
        Assert.Equal(versionId, activity.RouteVersionId);
        Assert.Equal(activityId, activity.ActivityId);
        Assert.Equal(typeId, activity.TypeId);
        Assert.False(activity.AvailableForSelection);
        // RUT-02 no aporta aquí validez de configuración: la fuente de catálogo debe verificarla.
        Assert.False(activity.HasValidConfiguration);
        var requirement = Assert.Single(snapshot.Requirements);
        Assert.Equal(requirementUnit, requirement.UnitId);
        Assert.Equal(versionId, requirement.RouteVersionId);
        Assert.Equal(typeId, requirement.TypeId);
        Assert.Equal(1, activity.Position);
        Assert.Equal(1, requirement.Position);
    }

    [Fact]
    public async Task MissingVersionRemainsMissing()
    {
        var store = new RouteStore(null);
        Assert.Null(await new RouteVersionSource(store).FindAsync(Guid.NewGuid(), CancellationToken.None));
    }

    [Fact]
    public async Task DoesNotConvertCancelledStoreReadsIntoAResult()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var store = new RouteStore(null);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new RouteVersionSource(store).FindAsync(Guid.NewGuid(), cancellation.Token));
    }

    private sealed class RouteStore(RouteVersionView? value) : IRouteStore
    {
        public Guid QueriedVersionId { get; private set; }
        public Task<RouteVersionView?> FindAsync(Guid versionId, CancellationToken cancellationToken)
        { cancellationToken.ThrowIfCancellationRequested(); QueriedVersionId = versionId; return Task.FromResult(value); }
        public Task<IReadOnlyList<RouteTypeOption>> GetTypesAsync(CancellationToken token) => throw new NotSupportedException();
        public Task<IReadOnlyList<RouteActivityOption>> GetActivitiesAsync(CancellationToken token) => throw new NotSupportedException();
        public Task<IReadOnlyList<RouteVersionView>> ListAsync(bool includeInactive, CancellationToken token) => throw new NotSupportedException();
        public Task<RouteCopyPreview?> PreviewAsync(Guid versionId, CancellationToken token) => throw new NotSupportedException();
        public Task<RouteWriteResult> CreateAsync(Guid actorId, RouteWriteInput input, CancellationToken token) => throw new NotSupportedException();
        public Task<RouteWriteResult> CopyAsync(Guid actorId, Guid versionId, RouteCopyInput input, CancellationToken token) => throw new NotSupportedException();
        public Task<RouteWriteResult> SetStatusAsync(Guid versionId, RouteStatusInput input, CancellationToken token) => throw new NotSupportedException();
    }
}
