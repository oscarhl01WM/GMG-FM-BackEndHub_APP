using Hub.Business.RouteAssignments;
using Hub.Models.RouteAssignments;
using Hub.Models.Activities;
using Hub.Repositories.Persistence;
using Hub.Repositories.RouteAssignments;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Hub.UnitTests.RouteAssignments;

public sealed class RouteAssignmentPersistenceTests
{
    [Fact]
    public async Task RejectsWriteWithoutTransactionBeforeChangingTheContext()
    {
        var options = new DbContextOptionsBuilder<HubDbContext>()
            .UseSqlServer("Server=127.0.0.1;Database=Unused;Integrated Security=true;TrustServerCertificate=true").Options;
        await using var db = new HubDbContext(options);
        var store = new RouteAssignmentRepository(db, new SqlRouteVersionLock(db));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => store.StageAsync(WriteSet(), default));
        Assert.Contains("transacción", error.Message);
        Assert.False(db.ChangeTracker.HasChanges());
    }

    [Fact]
    public async Task RejectsDuplicateLinksBeforeOpeningTheConnection()
    {
        var options = new DbContextOptionsBuilder<HubDbContext>()
            .UseSqlServer("Server=127.0.0.1;Database=Unused;Integrated Security=true;TrustServerCertificate=true").Options;
        await using var db = new HubDbContext(options);
        var write = WriteSet();
        var link = new RouteUnitLink(write.Route.Id, Guid.NewGuid(), RouteLinkKind.Requirement, Guid.NewGuid());
        var store = new RouteAssignmentRepository(db, new SqlRouteVersionLock(db));
        await Assert.ThrowsAsync<ArgumentException>(() => store.StageAsync(write with { Links = [link, link] }, default));
        Assert.False(db.ChangeTracker.HasChanges());
    }

    [Fact]
    public async Task EmptyAssignmentSourceHasStableBusinessSpecificRevision()
    {
        var options = new DbContextOptionsBuilder<HubDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new HubDbContext(options);
        var source = new ExistingActivityAssignmentSource(db);
        var firstId = Guid.NewGuid();
        var first = await source.FindActiveAsync(firstId, default);
        var second = await source.FindActiveAsync(firstId, default);
        var other = await source.FindActiveAsync(Guid.NewGuid(), default);
        Assert.Empty(first.Assignments);
        Assert.Equal(first.Revision, second.Revision);
        Assert.NotEqual(first.Revision, other.Revision);
        await Assert.ThrowsAsync<ArgumentException>(() => source.FindActiveAsync(Guid.Empty, default));
    }

    [Fact]
    public async Task AssignmentSourceReturnsOnlyActiveRowsForBusinessAndChangesRevisionWhenHidden()
    {
        var options = new DbContextOptionsBuilder<HubDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new HubDbContext(options);
        var student = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var type = Guid.NewGuid();
        var activity = new CatalogActivity(Guid.NewGuid(), type, "source", "Curso", true, "[]", "[]", actor, DateTimeOffset.UtcNow);
        db.CatalogActivities.Add(activity);
        ActivityAssignmentRow Row(Guid owner, int status) => new()
        {
            Id = Guid.NewGuid(), StudentId = owner, ActivityId = activity.Id, TypeId = type, Status = status,
            AssignedByUserId = actor, AssignedAtUtc = DateTimeOffset.UtcNow, CriterionSnapshot = "[]", TemplateSnapshot = "{}"
        };
        var active = Row(student, 0);
        db.ActivityAssignments.AddRange(active, Row(student, 1), Row(Guid.NewGuid(), 0));
        await db.SaveChangesAsync();
        var source = new ExistingActivityAssignmentSource(db);
        var visible = await source.FindActiveAsync(student, default);
        var candidate = Assert.Single(visible.Assignments);
        Assert.Equal(active.Id, candidate.AssignmentId);
        Assert.Null(candidate.Approval);
        Assert.True(candidate.AvailableForSelection);
        activity.ApplySource("Curso", false, actor, DateTimeOffset.UtcNow);
        await db.SaveChangesAsync();
        var hidden = await source.FindActiveAsync(student, default);
        Assert.False(Assert.Single(hidden.Assignments).AvailableForSelection);
        Assert.NotEqual(visible.Revision, hidden.Revision);
    }

    private static RouteAssignmentWriteSet WriteSet()
    {
        var route = new RouteAssignment(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow);
        return new RouteAssignmentWriteSet(route, "revision", null, [], [], [], new Dictionary<Guid, string>());
    }
}
