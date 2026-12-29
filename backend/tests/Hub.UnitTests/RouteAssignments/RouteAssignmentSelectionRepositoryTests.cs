using Hub.Business.RouteAssignments;
using Hub.Repositories.Persistence;
using Hub.Repositories.RouteAssignments;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Hub.UnitTests.RouteAssignments;

public sealed class RouteAssignmentSelectionRepositoryTests
{
    [Fact]
    public async Task StoredSelectionRetainsManualFilteredAndExcludedSetsOnlyForItsActor()
    {
        var options = new DbContextOptionsBuilder<HubDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new HubDbContext(options);
        var repository = new RouteAssignmentSelectionRepository(db);
        var actor = Guid.NewGuid(); var manual = Guid.NewGuid(); var filtered = Guid.NewGuid(); var excluded = Guid.NewGuid();
        var selection = new RouteSelectionSnapshot(Guid.NewGuid(), actor, Guid.NewGuid(), [manual], [filtered, excluded], [excluded]);
        Assert.True(await repository.CreateAsync(selection, default));
        var saved = await repository.FindForActorAsync(actor, selection.Id, default);
        Assert.NotNull(saved);
        Assert.Equal(new[] { manual, filtered }.Order(), saved.SelectedIds.Order());
        Assert.Equal(selection.Revision, saved.Revision);
        Assert.Null(await repository.FindForActorAsync(Guid.NewGuid(), selection.Id, default));
    }
}
