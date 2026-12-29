using Hub.Business.Routes;
using Xunit;

namespace Hub.UnitTests.Routes;

public sealed class RouteVersionEditingTests
{
    [Fact]
    public async Task RejectsDuplicateConcreteActivitiesWithoutCallingRepository()
    {
        var editor = new Editor();
        var service = new RouteVersionEditingService(editor);
        var activity = Guid.NewGuid();
        var result = await service.EditAsync(Guid.NewGuid(), Guid.NewGuid(),
            new RouteVersionEditInput(Convert.ToBase64String(new byte[8]), "Ruta",
                [new(activity, 1), new(activity, 2)], []), default);
        Assert.Equal("repetition_not_allowed", result.Code);
        Assert.False(editor.Called);
    }

    [Fact]
    public async Task RejectsInvalidTokenAndForeignEmptyIdentity()
    {
        var editor = new Editor();
        var service = new RouteVersionEditingService(editor);
        var input = new RouteVersionEditInput("bad", "Ruta", [new(Guid.NewGuid(), 1)], []);
        Assert.Equal("invalid_input", (await service.EditAsync(Guid.NewGuid(), Guid.NewGuid(), input, default)).Code);
        Assert.False(editor.Called);
    }

    [Fact]
    public async Task DelegatesValidElementsForTransactionalHistoryCheck()
    {
        var editor = new Editor();
        var service = new RouteVersionEditingService(editor);
        var unit = Guid.NewGuid();
        var input = new RouteVersionEditInput(Convert.ToBase64String(new byte[8]), "Ruta",
            [new(Guid.NewGuid(), 1, unit)], [new(Guid.NewGuid(), 1)]);
        Assert.Equal("version_assigned", (await service.EditAsync(Guid.NewGuid(), Guid.NewGuid(), input, default)).Code);
        Assert.True(editor.Called);
        Assert.Equal(unit, editor.Input!.Activities![0].ElementId);
    }

    private sealed class Editor : IRouteVersionEditor
    {
        public bool Called { get; private set; }
        public RouteVersionEditInput? Input { get; private set; }
        public Task<RouteWriteResult> EditAsync(Guid actor, Guid version, RouteVersionEditInput input, CancellationToken token)
        {
            Called = true;
            Input = input;
            return Task.FromResult(new RouteWriteResult("version_assigned"));
        }
    }
}
