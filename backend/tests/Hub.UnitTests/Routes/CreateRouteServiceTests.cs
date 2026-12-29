using Hub.Business.Routes;
using Xunit;

namespace Hub.UnitTests.Routes;

public sealed class CreateRouteServiceTests
{
    private static readonly Guid ActivityId = Guid.NewGuid();
    private static readonly Guid TypeId = Guid.NewGuid();
    private static readonly Guid Actor = Guid.NewGuid();

    [Theory]
    [InlineData(true, "repetition_not_allowed", false)]
    [InlineData(false, "repetition_not_allowed", false)]
    public async Task RepeatedActivityIsRejectedRegardlessOfPlaceholder(bool placeholder, string expected, bool writes)
    {
        var store = new FakeRouteStore { Placeholder = placeholder };
        var input = new RouteWriteInput("Ruta", [new(ActivityId, 1), new(ActivityId, 2)], []);
        var result = await new CreateRouteService(store).CreateAsync(Actor, input, CancellationToken.None);
        Assert.Equal(expected, result.Code);
        Assert.Equal(writes, store.Created);
    }

    [Fact]
    public async Task RepeatedTypeRequirementsAreAllowed()
    {
        var store = new FakeRouteStore { Placeholder = true };
        var input = new RouteWriteInput("Ruta", [], [new(TypeId, 1), new(TypeId, 2)]);
        var result = await new CreateRouteService(store).CreateAsync(Actor, input, CancellationToken.None);
        Assert.Equal("created", result.Code);
        Assert.True(store.Created);
    }

    [Theory]
    [InlineData(true, "created", true)]
    [InlineData(false, "requirement_not_allowed", false)]
    public async Task NewRequirementRequiresAnEnabledType(bool placeholder, string expected, bool writes)
    {
        var store = new FakeRouteStore { Placeholder = placeholder };
        var result = await new CreateRouteService(store).CreateAsync(Actor, new("Ruta", [], [new(TypeId, 1)]), CancellationToken.None);
        Assert.Equal(expected, result.Code);
        Assert.Equal(writes, store.Created);
    }

    [Fact]
    public async Task EmptyRouteIsRejectedWithoutWriting()
    {
        var store = new FakeRouteStore();
        var result = await new CreateRouteService(store).CreateAsync(Actor, new("Ruta", [], []), CancellationToken.None);
        Assert.Equal("invalid_input", result.Code);
        Assert.False(store.Created);
    }

    [Fact]
    public async Task UnavailableActivityIsRejectedWithoutWriting()
    {
        var store = new FakeRouteStore { Available = false };
        var result = await new CreateRouteService(store).CreateAsync(Actor, new("Ruta", [new(ActivityId, 1)], []), CancellationToken.None);
        Assert.Equal("selection_unavailable", result.Code);
        Assert.False(store.Created);
    }

    private sealed class FakeRouteStore : IRouteStore
    {
        public bool Created { get; private set; }
        public bool Placeholder { get; init; }
        public bool Available { get; init; } = true;
        public Task<IReadOnlyList<RouteActivityOption>> GetActivitiesAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<RouteActivityOption>>(Available ? [new(ActivityId, "Actividad", TypeId, "Tipo", Placeholder)] : []);
        public Task<IReadOnlyList<RouteTypeOption>> GetTypesAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<RouteTypeOption>>([new(TypeId, "Tipo", Placeholder)]);
        public Task<RouteWriteResult> CreateAsync(Guid actorId, RouteWriteInput input, CancellationToken cancellationToken)
        { Created = true; return Task.FromResult(new RouteWriteResult("created")); }
        public Task<IReadOnlyList<RouteVersionView>> ListAsync(bool includeInactive, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<RouteVersionView?> FindAsync(Guid versionId, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<RouteCopyPreview?> PreviewAsync(Guid versionId, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<RouteWriteResult> CopyAsync(Guid actorId, Guid versionId, RouteCopyInput input, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<RouteWriteResult> SetStatusAsync(Guid versionId, RouteStatusInput input, CancellationToken cancellationToken) => throw new NotImplementedException();
    }
}
