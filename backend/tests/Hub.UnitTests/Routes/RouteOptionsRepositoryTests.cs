using Hub.Models.Activities;
using Hub.Models.ActivityTypes;
using Hub.Repositories.Persistence;
using Hub.Repositories.Routes;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Hub.UnitTests.Routes;

public sealed class RouteOptionsRepositoryTests
{
    [Fact]
    public async Task SelectorsExposeCurrentFlagAndExcludeHiddenActivities()
    {
        var options = new DbContextOptionsBuilder<HubDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new HubDbContext(options);
        var actor = Guid.NewGuid();
        var placeholder = new ActivityType(Guid.NewGuid(), "Con repetición", "placeholder", "select");
        placeholder.UpdatePlaceholder(true);
        var single = new ActivityType(Guid.NewGuid(), "Sin repetición", "single", "select");
        db.ActivityTypes.AddRange(placeholder, single);
        db.CatalogActivities.AddRange(
            new CatalogActivity(Guid.NewGuid(), placeholder.Id, "visible", "Visible", true, "[]", "[]", actor, DateTimeOffset.UtcNow),
            new CatalogActivity(Guid.NewGuid(), placeholder.Id, "hidden", "Oculta", false, "[]", "[]", actor, DateTimeOffset.UtcNow),
            new CatalogActivity(Guid.NewGuid(), single.Id, "single", "Única", true, "[]", "[]", actor, DateTimeOffset.UtcNow));
        await db.SaveChangesAsync();
        var repository = new RouteCreationRepository(db);
        var activities = await repository.GetActivitiesAsync(CancellationToken.None);
        Assert.Equal(2, activities.Count);
        Assert.DoesNotContain(activities, x => x.Name == "Oculta");
        Assert.True(Assert.Single(activities, x => x.Name == "Visible").IsPlaceholder);
        Assert.False(Assert.Single(activities, x => x.Name == "Única").IsPlaceholder);
        placeholder.UpdatePlaceholder(false);
        await db.SaveChangesAsync();
        Assert.False(Assert.Single(await repository.GetTypesAsync(CancellationToken.None), x => x.Id == placeholder.Id).IsPlaceholder);
    }
}
