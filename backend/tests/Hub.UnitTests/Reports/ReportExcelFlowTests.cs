using System.Text.Json;
using ClosedXML.Excel;
using Hub.Api.Reports;
using Hub.Business.ActivityResults;
using Hub.Business.Identity;
using Hub.Business.ActivityTracking;
using Hub.Business.Authorization;
using Hub.Business.Reports;
using Hub.Business.RouteAssignments;
using Hub.Business.Students;
using Hub.Models.Enums;
using Hub.Models.Identity;
using Hub.Models.Students;
using Hub.Repositories.Persistence;
using Hub.Repositories.Reports;
using Microsoft.EntityFrameworkCore;
using Hub.UnitTests.Authorization;
using Hub.UnitTests.Students;
using Xunit;

namespace Hub.UnitTests.Reports;

public sealed class ReportExcelFlowTests
{
    [Theory]
    [InlineData("student-route-progress", "student", "hubspotDealId")]
    [InlineData("activity-tracking", "activity", "assigned")]
    [InlineData("student-activity-results", "student", "hubspotDealId")]
    public async Task GeneratesTwentySevenRowsAndOnlySelectedColumns(string report, string first, string second)
    {
        var accounts = new CoordinationBusinessAuthorizationTests.Fixture();
        var actor = accounts.AddAccount(UserRole.SuperAdmin).Id;
        var auth = new ReportAuthorization(accounts.Service, new BusinessBatchAuthorizationService(accounts.Service));
        var references = Enumerable.Range(0, 27).Select(i => new StudentReference(Guid.NewGuid(), $"deal-{i:000}", $"contact-{i:000}")).ToArray();
        var store = new StudentCacheServiceTests.Store();
        var now = DateTimeOffset.UtcNow;
        foreach (var item in references)
            store.Profiles[item.Id] = new StudentCrmCacheRecord(item.Id, 0, item.HubspotContactId)
            { State = "Activo", Pipeline = "pipeline", Archived = false, FirstName = item.HubspotDealId,
              DealState = StudentCacheComponentState.Available, ContactState = StudentCacheComponentState.Available,
              DealFetchedAtUtc = now, ContactFetchedAtUtc = now, PeriodRead = true, PeriodFetchedAtUtc = now };
        var directory = new Directory(references);
        var cache = new StudentCacheService(store, TimeProvider.System, TimeSpan.FromHours(8), 100);
        var owners = new References();
        var version = Guid.NewGuid(); var route = Guid.NewGuid(); var type = Guid.NewGuid();
        var activities = Enumerable.Range(0, 27).Select(i => new ReportRouteActivity(version, Guid.NewGuid(), $"Taller {i:000}", type, "Tipo")).ToArray();
        var source = new ReportExportDataSource(
            new StudentRouteProgressReportService(directory, cache, auth, new Progress(), owners, "pipeline"),
            new ActivityTrackingReportService(directory, cache, auth, new Aggregate(new([new(version, route, 1, "Ruta", true)], activities, [])), owners),
            new StudentActivityResultsReportService(directory, cache, auth, new Assignments(references), new Results(), owners, "pipeline"));
        var options = new DbContextOptionsBuilder<HubDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new HubDbContext(options);
        var sessionId = Guid.NewGuid();
        db.Sessions.Add(new UserSession { Id = sessionId, UserId = actor, CreatedAtUtc = now, ExpiresAtUtc = now.AddHours(1) });
        await db.SaveChangesAsync();
        var session = new ReportSessionValidator(db, new Context(sessionId), new Clock(now));
        var columns = new ReportExportColumnAuthorization(auth, session);
        var service = new ReportExportService(directory, auth, source, new ReportWorkbookWriter(), columns,
            new ReportExportAuthorization(auth, session, columns));
        var bytes = await service.ExportAsync(actor, report, new Dictionary<string, JsonElement>(), [first, second], false, default);
        using var workbook = new XLWorkbook(new MemoryStream(bytes));
        var sheet = workbook.Worksheet(1);
        Assert.Equal(28, sheet.LastRowUsed()!.RowNumber());
        Assert.Equal(2, sheet.LastColumnUsed()!.ColumnNumber());
        Assert.Equal(report == "activity-tracking" ? "Actividad" : "Estudiante", sheet.Cell(1, 1).GetString());
        Assert.Equal(report == "activity-tracking" ? "Asignados" : "ID de negocio en HubSpot", sheet.Cell(1, 2).GetString());
        Assert.Equal(27, Enumerable.Range(2, 27).Select(row => sheet.Cell(row, 1).GetString()).Distinct().Count());
    }
    private sealed class Directory(IReadOnlyList<StudentReference> items) : IStudentDirectoryRepository
    {
        public Task<IReadOnlyList<StudentReference>> ListAsync(CancellationToken token) => Task.FromResult(items);
        public Task<StudentReference?> FindAsync(Guid id, CancellationToken token) => Task.FromResult<StudentReference?>(items.FirstOrDefault(item => item.Id == id));
    }
    private sealed class References : ICoordinationReferenceService
    {
        public string Protect(Guid actor, string owner) => owner;
        public string? Unprotect(Guid actor, string token) => token;
    }
    private sealed class Progress : IRouteProgressSource
    {
        public Task<IReadOnlyDictionary<Guid, RouteProgressSummary>> ReadAsync(Guid actor, IReadOnlyCollection<Guid> ids, CancellationToken token) =>
            Task.FromResult<IReadOnlyDictionary<Guid, RouteProgressSummary>>(ids.ToDictionary(id => id, _ =>
                new RouteProgressSummary(new("no_route", null, null, 0), "no_route", new("no_route", null))));
    }
    private sealed class Aggregate(ActivityTrackingReportSnapshot snapshot) : IActivityTrackingReportQuery
    {
        public Task<ActivityTrackingReportSnapshot> ReadAsync(IReadOnlyList<Guid> ids, CancellationToken token) => Task.FromResult(snapshot);
    }
    private sealed class Assignments(IReadOnlyList<StudentReference> items) : IIndividualAssignmentQuery
    {
        public Task<IReadOnlyList<TrackingAssignment>> ReadAsync(IReadOnlyList<Guid> ids, CancellationToken token) =>
            Task.FromResult<IReadOnlyList<TrackingAssignment>>(items.Where(item => ids.Contains(item.Id))
                .Select(item => new TrackingAssignment(item.Id, item.Id, false, "Tipo", "Curso", "[]", "{}", null, null, null)).ToArray());
    }
    private sealed class Results : IIndividualResultsSource
    {
        public Task<IReadOnlyDictionary<Guid, IndividualResult>> ReadAsync(IReadOnlyList<Guid> ids, CancellationToken token) =>
            Task.FromResult<IReadOnlyDictionary<Guid, IndividualResult>>(ids.ToDictionary(id => id, _ => new IndividualResult(
                new("available", "pending"), new("available", "complete"), new("available", "not_completed"), new("missing"),
                new("available", []), new("available", []))));
    }
    private sealed class Context(Guid id) : IResultSessionContext { public Guid? SessionId => id; }
    private sealed class Clock(DateTimeOffset now) : IClock { public DateTimeOffset UtcNow => now; }
}
