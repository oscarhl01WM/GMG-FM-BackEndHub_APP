using Hub.Models.Activities;
using Hub.Models.ActivityTypes;
using Hub.Models.Routes;
using Hub.Repositories.ActivityTracking;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Hub.UnitTests.ActivityTracking;

public sealed class ActivityTrackingQueryTests
{
    [Fact]
    public async Task ReadsOnlyAuthorizedAssignmentsAndUsesCurrentRouteForEach()
    {
        var options = new DbContextOptionsBuilder<HubDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new HubDbContext(options);
        var student = Guid.NewGuid(); var other = Guid.NewGuid(); var actor = Guid.NewGuid(); var typeId = Guid.NewGuid();
        var type = new ActivityType(typeId, "Gira", "gira", "text");
        var activity = new CatalogActivity(Guid.NewGuid(), typeId, "source", "Museo", true, "[]", "[]", actor, DateTimeOffset.UtcNow);
        var version = new RouteVersion(Guid.NewGuid(), Guid.NewGuid(), 2, "Ruta actual", true, null, actor, DateTimeOffset.UtcNow);
        db.ActivityTypes.Add(type); db.CatalogActivities.Add(activity); db.RouteVersions.Add(version);
        db.RouteAssignments.Add(new RouteAssignmentRow { Id = Guid.NewGuid(), StudentId = student, RouteVersionId = version.Id, Status = 0, CreatedByUserId = actor });
        ActivityAssignmentRow Row(Guid studentId, int status) => new() { Id = Guid.NewGuid(), StudentId = studentId,
            ActivityId = activity.Id, TypeId = typeId, Status = status, AssignedByUserId = actor,
            CriterionSnapshot = "[]", TemplateSnapshot = "{}" };
        db.ActivityAssignments.AddRange(Row(student, 0), Row(student, 1), Row(other, 0));
        await db.SaveChangesAsync();
        var result = await new SqlActivityTrackingQuery(db).ReadAsync([student], default);
        Assert.Equal(2, result.Count);
        Assert.All(result, row => { Assert.Equal("Ruta actual", row.RouteName); Assert.Equal(2, row.RouteVersion); });
        Assert.Contains(result, row => row.Retired);
        Assert.DoesNotContain(result, row => row.StudentId == other);
    }

    [Fact]
    public async Task BusinessWithoutRouteRemainsVisible()
    {
        var options = new DbContextOptionsBuilder<HubDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new HubDbContext(options);
        var student = Guid.NewGuid(); var actor = Guid.NewGuid(); var typeId = Guid.NewGuid();
        var activity = new CatalogActivity(Guid.NewGuid(), typeId, "source", "Curso", true, "[]", "[]", actor, DateTimeOffset.UtcNow);
        db.ActivityTypes.Add(new ActivityType(typeId, "Curso", "curso", "text"));
        db.CatalogActivities.Add(activity);
        db.ActivityAssignments.Add(new ActivityAssignmentRow { Id = Guid.NewGuid(), StudentId = student, ActivityId = activity.Id,
            TypeId = typeId, AssignedByUserId = actor, CriterionSnapshot = "[]", TemplateSnapshot = "{}" });
        await db.SaveChangesAsync();
        var row = Assert.Single(await new SqlActivityTrackingQuery(db).ReadAsync([student], default));
        Assert.Null(row.RouteVersionId);
        Assert.False(row.RouteUnavailable);
    }
}
