using System.Text.Json;
using Hub.Business.Activities;
using Hub.Business.ActivityResults;
using Hub.Business.ActivityTracking;
using Hub.Business.Authorization;
using Hub.Business.Reports;
using Hub.Business.Students;
using Hub.Models.Activities;
using Hub.Models.ActivityTypes;
using Hub.Models.Enums;
using Hub.Models.Routes;
using Hub.Models.Students;
using Hub.Repositories.Persistence;
using Hub.Repositories.Reports;
using Hub.UnitTests.Authorization;
using Hub.UnitTests.Students;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Hub.UnitTests.Reports;

public sealed class ActivityTrackingReportScenarioTests
{
    [Theory]
    [InlineData(UserRole.SuperAdmin)]
    [InlineData(UserRole.Coordination)]
    public async Task AggregatesActiveBusinessesAcrossVersionsWithoutHistoricalAssignments(UserRole role)
    {
        var options = new DbContextOptionsBuilder<HubDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new HubDbContext(options);
        var fixture = new CoordinationBusinessAuthorizationTests.Fixture();
        var actor = fixture.AddAccount(role);
        var first = new StudentReference(Guid.NewGuid(), "deal-1", "contact-1");
        var second = new StudentReference(Guid.NewGuid(), "deal-2", "contact-2");
        var historical = new StudentReference(Guid.NewGuid(), "deal-3", "contact-3");
        var now = DateTimeOffset.UtcNow; var route = Guid.NewGuid(); var type = new ActivityType(Guid.NewGuid(), "Tipo", "tipo", "text");
        CatalogActivity Activity(string name) => new(Guid.NewGuid(), type.Id, name, name, true, "[]", "[]", actor.Id, now);
        var approved = Activity("Aprobada"); var failed = Activity("Reprobada"); var direct = Activity("Directa");
        var old = new RouteVersion(Guid.NewGuid(), route, 1, "Nombre anterior", false, null, actor.Id, now);
        var current = new RouteVersion(Guid.NewGuid(), route, 2, "Nombre vigente", true, null, actor.Id, now);
        var historicalOnly = new RouteVersion(Guid.NewGuid(), Guid.NewGuid(), 1, "Solo histórica", false, null, actor.Id, now);
        db.ActivityTypes.Add(type); db.CatalogActivities.AddRange(approved, failed, direct); db.RouteVersions.AddRange(old, current, historicalOnly);
        db.RouteVersionActivities.AddRange(new RouteVersionActivity(Guid.NewGuid(), old.Id, approved.Id, 1),
            new RouteVersionActivity(Guid.NewGuid(), old.Id, failed.Id, 2), new RouteVersionActivity(Guid.NewGuid(), current.Id, approved.Id, 1),
            new RouteVersionActivity(Guid.NewGuid(), current.Id, failed.Id, 2), new RouteVersionActivity(Guid.NewGuid(), historicalOnly.Id, direct.Id, 1));
        var routeAssignment = new RouteAssignmentRow { Id = Guid.NewGuid(), StudentId = first.Id, RouteVersionId = old.Id, Status = 0 };
        db.RouteAssignments.AddRange(routeAssignment, new RouteAssignmentRow { Id = Guid.NewGuid(), StudentId = historical.Id, RouteVersionId = historicalOnly.Id, Status = 0 });
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var criterion = JsonSerializer.Serialize(new[] { new ActivityCriterion("passFail", null) }, json);
        var template = JsonSerializer.Serialize(new ActivityTemplateView(1, [], [], []), json);
        ActivityAssignmentRow Assignment(StudentReference student, CatalogActivity activity, int status = 0) => new() { Id = Guid.NewGuid(), StudentId = student.Id,
            ActivityId = activity.Id, TypeId = type.Id, Status = status, AssignedByUserId = actor.Id, CriterionSnapshot = criterion, TemplateSnapshot = template };
        var a = Assignment(first, approved); var b = Assignment(first, failed); var c = Assignment(second, direct);
        db.ActivityAssignments.AddRange(a, b, c, Assignment(first, approved, 1), Assignment(historical, direct));
        RouteUnitLinkRow Link(ActivityAssignmentRow assignment) => new() { Id = Guid.NewGuid(), RouteAssignmentId = routeAssignment.Id,
            StudentId = first.Id, RouteVersionId = old.Id, ActivityAssignmentId = assignment.Id, ActivityId = assignment.ActivityId, TypeId = type.Id };
        db.RouteUnitLinks.AddRange(Link(a), Link(b));
        string Values(bool value) => JsonSerializer.Serialize(new ActivityResultValues(JsonSerializer.SerializeToElement(value), [], []), json);
        db.ActivityResults.AddRange(new ActivityResultRow { Id = Guid.NewGuid(), AssignmentId = a.Id, Version = Guid.NewGuid(), Values = Values(true) },
            new ActivityResultRow { Id = Guid.NewGuid(), AssignmentId = b.Id, Version = Guid.NewGuid(), Values = Values(false) });
        await db.SaveChangesAsync();
        var store = new StudentCacheServiceTests.Store();
        void Cache(StudentReference student, string state, string period) => store.Profiles[student.Id] = new(student.Id, 0, student.HubspotContactId)
        { State = state, Pipeline = "pipeline", Archived = false, Period = period, PeriodRead = true, PeriodFetchedAtUtc = now,
          DealState = StudentCacheComponentState.Available, DealFetchedAtUtc = now };
        Cache(first, "Activo", "2026"); Cache(second, "Activo", "2027"); Cache(historical, "Egresado", "2026");
        var service = new ActivityTrackingReportService(new Directory([first, second, historical]),
            new StudentCacheService(store, TimeProvider.System, TimeSpan.FromHours(8), 100),
            new ReportAuthorization(fixture.Service, new BusinessBatchAuthorizationService(fixture.Service)), new Query(db), new References());
        var page = await service.ListAsync(actor.Id, new(), default);
        Assert.False(page.DataStatus.Partial);
        Assert.Equal(3, page.Items.Count);
        var firstRow = Assert.Single(page.Items, item => item.ActivityId == approved.Id);
        Assert.Equal((1, 0, 1), (firstRow.Assigned, firstRow.InProgress, firstRow.Completed));
        Assert.Equal("Nombre vigente", firstRow.RouteName);
        var secondRow = Assert.Single(page.Items, item => item.ActivityId == failed.Id);
        Assert.Equal((1, 1, 0), (secondRow.Assigned, secondRow.InProgress, secondRow.Completed));
        var directRow = Assert.Single(page.Items, item => item.ActivityId == direct.Id);
        Assert.Null(directRow.RouteId);
        Assert.Equal((1, 1, 0), (directRow.Assigned, directRow.InProgress, directRow.Completed));
        Assert.DoesNotContain(page.Filters.Routes, item => item.Name == "Solo histórica");
        var filtered = await service.ListAsync(actor.Id, new(Period: "2027"), default);
        Assert.Equal(0, Assert.Single(filtered.Items, item => item.ActivityId == approved.Id).Assigned);
        Assert.Equal(0, Assert.Single(filtered.Items, item => item.ActivityId == failed.Id).Assigned);
        Assert.Equal(1, Assert.Single(filtered.Items, item => item.ActivityId == direct.Id).Assigned);
    }

    private sealed class Directory(IReadOnlyList<StudentReference> items) : IStudentDirectoryRepository
    {
        public Task<IReadOnlyList<StudentReference>> ListAsync(CancellationToken token) => Task.FromResult(items);
        public Task<StudentReference?> FindAsync(Guid id, CancellationToken token) => throw new NotSupportedException();
    }
    private sealed class Query(HubDbContext db) : IActivityTrackingReportQuery
    {
        public Task<ActivityTrackingReportSnapshot> ReadAsync(IReadOnlyList<Guid> ids, CancellationToken token) =>
            new ActivityTrackingReportQuery(db).ReadProjectionAsync(ids, token);
    }
    private sealed class References : ICoordinationReferenceService
    {
        public string Protect(Guid actor, string owner) => "token-" + owner;
        public string? Unprotect(Guid actor, string token) => null;
    }
}
