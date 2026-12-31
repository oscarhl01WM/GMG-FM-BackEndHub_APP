using Hub.Models.Activities;
using Hub.Models.ActivityTypes;
using Hub.Models.Routes;
using Hub.Repositories.Persistence;
using Hub.Repositories.Reports;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Hub.UnitTests.Reports;

public sealed class ActivityTrackingReportQueryTests
{
    [Fact]
    public async Task OrdinaryReportReadDoesNotRequireAnExplicitLongRunningTransaction()
    {
        var options = new DbContextOptionsBuilder<HubDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new HubDbContext(options);
        var report = await new ActivityTrackingReportQuery(db).ReadAsync([], default);
        Assert.Empty(report.Assignments);
        Assert.Null(db.Database.CurrentTransaction);
    }

    [Fact]
    public async Task ReadsOnlyAuthorizedActiveAssignmentsAndUsesOnlyCurrentRouteLinks()
    {
        var options = new DbContextOptionsBuilder<HubDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new HubDbContext(options);
        var actor = Guid.NewGuid(); var student = Guid.NewGuid(); var other = Guid.NewGuid();
        var type = new ActivityType(Guid.NewGuid(), "Tipo", "tipo", "text");
        var activity = new CatalogActivity(Guid.NewGuid(), type.Id, "source", "Actividad", true, "[]", "[]", actor, DateTimeOffset.UtcNow);
        var current = new RouteVersion(Guid.NewGuid(), Guid.NewGuid(), 1, "Actual", false, null, actor, DateTimeOffset.UtcNow);
        var inactive = new RouteVersion(Guid.NewGuid(), Guid.NewGuid(), 1, "No asignada", false, null, actor, DateTimeOffset.UtcNow);
        var active = new RouteVersion(Guid.NewGuid(), Guid.NewGuid(), 1, "Catálogo", true, null, actor, DateTimeOffset.UtcNow);
        db.ActivityTypes.Add(type); db.CatalogActivities.Add(activity); db.RouteVersions.AddRange(current, inactive, active);
        db.RouteVersionActivities.Add(new(Guid.NewGuid(), active.Id, activity.Id, 1));
        var route = new RouteAssignmentRow { Id = Guid.NewGuid(), StudentId = student, RouteVersionId = current.Id, Status = 0 };
        var historical = new RouteAssignmentRow { Id = Guid.NewGuid(), StudentId = student, RouteVersionId = inactive.Id, Status = 1 };
        db.RouteAssignments.AddRange(route, historical);
        ActivityAssignmentRow Assignment(Guid who, int status) => new() { Id = Guid.NewGuid(), StudentId = who,
            ActivityId = activity.Id, TypeId = type.Id, Status = status, CriterionSnapshot = "[]", TemplateSnapshot = "{}" };
        var linked = Assignment(student, 0); var direct = Assignment(student, 0); var retired = Assignment(student, 1);
        db.ActivityAssignments.AddRange(linked, direct, retired, Assignment(other, 0));
        db.RouteUnitLinks.AddRange(
            new RouteUnitLinkRow { Id = Guid.NewGuid(), RouteAssignmentId = route.Id, StudentId = student, RouteVersionId = current.Id, ActivityAssignmentId = linked.Id, ActivityId = activity.Id, TypeId = type.Id },
            new RouteUnitLinkRow { Id = Guid.NewGuid(), RouteAssignmentId = historical.Id, StudentId = student, RouteVersionId = inactive.Id, ActivityAssignmentId = direct.Id, ActivityId = activity.Id, TypeId = type.Id });
        await db.SaveChangesAsync();
        var snapshot = await new ActivityTrackingReportQuery(db).ReadProjectionAsync([student], default);
        Assert.Equal(2, snapshot.Assignments.Count);
        Assert.Equal(current.Id, Assert.Single(snapshot.Assignments, item => item.AssignmentId == linked.Id).RouteVersionId);
        Assert.Null(Assert.Single(snapshot.Assignments, item => item.AssignmentId == direct.Id).RouteVersionId);
        Assert.Contains(snapshot.Versions, version => version.VersionId == current.Id);
        Assert.Contains(snapshot.Versions, version => version.VersionId == active.Id);
        Assert.DoesNotContain(snapshot.Versions, version => version.VersionId == inactive.Id);
        Assert.Single(snapshot.RouteActivities);
        db.RouteUnitLinks.Add(new RouteUnitLinkRow { Id = Guid.NewGuid(), RouteAssignmentId = route.Id, StudentId = student,
            RouteVersionId = current.Id, ActivityAssignmentId = direct.Id, ActivityId = activity.Id, TypeId = type.Id });
        await db.SaveChangesAsync();
        var relinked = await new ActivityTrackingReportQuery(db).ReadProjectionAsync([student], default);
        Assert.Equal(current.Id, Assert.Single(relinked.Assignments, item => item.AssignmentId == direct.Id).RouteVersionId);
        Assert.Equal(2, relinked.Assignments.Count);
    }
}
