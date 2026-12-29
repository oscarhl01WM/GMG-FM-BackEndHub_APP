using Hub.Business.Routes;
using Hub.Models.Activities;
using Hub.Models.ActivityTypes;
using Hub.Models.Routes;
using Hub.Repositories.Persistence;
using Hub.Repositories.Routes;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Hub.UnitTests.Routes;

public sealed class CopyRouteVersionServiceTests
{
    [Fact]
    public void DuplicateSourceElementsMustBeRemovedBeforeCopying()
    {
        var activityId = Guid.NewGuid();
        var source = new[]
        {
            new RouteActivityInput(activityId, 1, Guid.NewGuid()),
            new RouteActivityInput(activityId, 2, Guid.NewGuid())
        };

        Assert.Equal(activityId, Assert.Single(RouteInputRules.FindDuplicateActivityIds(source.Select(x => x.ActivityId))));
        var corrected = source.Skip(1).ToArray();
        Assert.Empty(RouteInputRules.FindDuplicateActivityIds(corrected.Select(x => x.ActivityId)));
        Assert.Equal(2, source.Length);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PreviewReportsDuplicateActivitiesWithoutChangingTheSource(bool placeholder)
    {
        var options = new DbContextOptionsBuilder<HubDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new HubDbContext(options);
        var actor = Guid.NewGuid();
        var type = new ActivityType(Guid.NewGuid(), "Tipo", "type", "select");
        type.UpdatePlaceholder(placeholder);
        var activity = new CatalogActivity(Guid.NewGuid(), type.Id, "value", "Curso", true, "[]", "[]", actor, DateTimeOffset.UtcNow);
        var route = new Route(Guid.NewGuid(), actor, DateTimeOffset.UtcNow);
        var version = new RouteVersion(Guid.NewGuid(), route.Id, 1, "Ruta", true, null, actor, DateTimeOffset.UtcNow);
        var first = new RouteVersionActivity(Guid.NewGuid(), version.Id, activity.Id, 1);
        var second = new RouteVersionActivity(Guid.NewGuid(), version.Id, activity.Id, 2);
        db.ActivityTypes.Add(type);
        db.CatalogActivities.Add(activity);
        db.Routes.Add(route);
        db.RouteVersions.Add(version);
        db.RouteVersionActivities.AddRange(first, second);
        db.RouteVersionRequirements.AddRange(
            new RouteVersionRequirement(Guid.NewGuid(), version.Id, type.Id, 1),
            new RouteVersionRequirement(Guid.NewGuid(), version.Id, type.Id, 2));
        await db.SaveChangesAsync();

        var preview = await new CopyRouteVersionService(new RouteCreationRepository(db))
            .PreviewAsync(version.Id, CancellationToken.None);

        Assert.NotNull(preview);
        Assert.Equal(activity.Id, Assert.Single(preview.RepetitionConflicts));
        Assert.Equal(2, preview.Activities.Count);
        Assert.Equal(2, preview.Requirements.Count);
        Assert.Equal(2, await db.RouteVersionActivities.CountAsync(x => x.RouteVersionId == version.Id));
        Assert.Equal(2, await db.RouteVersionRequirements.CountAsync(x => x.RouteVersionId == version.Id));
    }
}
