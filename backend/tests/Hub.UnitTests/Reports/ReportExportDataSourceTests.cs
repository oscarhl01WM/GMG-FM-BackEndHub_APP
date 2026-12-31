using System.Text.Json;
using Hub.Business.ActivityTracking;
using Hub.Business.Authorization;
using Hub.Business.Reports;
using Hub.Business.RouteAssignments;
using Hub.Business.Students;
using Hub.Models.Enums;
using Hub.Models.Students;
using Hub.UnitTests.Authorization;
using Hub.UnitTests.Students;
using Xunit;

namespace Hub.UnitTests.Reports;

public sealed class ReportExportDataSourceTests
{
    [Fact]
    public async Task AggregateExportsAllRowsAndOnlySelectedColumns()
    {
        var f = new CoordinationBusinessAuthorizationTests.Fixture();
        var actor = f.AddAccount(UserRole.SuperAdmin).Id;
        var authorization = new ReportAuthorization(f.Service, new BusinessBatchAuthorizationService(f.Service));
        var directory = new Directory();
        var cache = new StudentCacheService(new StudentCacheServiceTests.Store(), TimeProvider.System, TimeSpan.FromHours(8), 100);
        var reference = new References();
        var version = Guid.NewGuid(); var route = Guid.NewGuid(); var type = Guid.NewGuid();
        var activities = Enumerable.Range(0, 27).Reverse()
            .Select(i => new ReportRouteActivity(version, Guid.NewGuid(), $"Taller {i:000}", type, "Tipo")).ToArray();
        var snapshot = new ActivityTrackingReportSnapshot([new(version, route, 1, "Ruta", true)], activities, []);
        var source = new ReportExportDataSource(
            new StudentRouteProgressReportService(directory, cache, authorization, new Progress(), reference, "pipeline"),
            new ActivityTrackingReportService(directory, cache, authorization, new Aggregate(snapshot), reference),
            new StudentActivityResultsReportService(directory, cache, authorization, new Assignments(), new Results(), reference, "pipeline"));
        var selection = ReportExportSelection.Create("activity-tracking", ["activity", "assigned"], false,
            new HashSet<string> { "activity", "assigned" });
        var result = await source.ReadAsync(actor, selection, new Dictionary<string, JsonElement>(), [], default);
        Assert.Equal(27, result.Rows.Count);
        Assert.Equal("Taller 000", result.Rows[0][0].Value);
        Assert.Equal(0, result.Rows[0][1].Value);
        Assert.All(result.Rows, row => Assert.Equal(2, row.Count));
        Assert.False(result.Partial);
    }
    [Theory]
    [InlineData("student-route-progress")]
    [InlineData("student-activity-results")]
    public async Task IndividualReportsExportAllRowsOnlyForAuthorizedBusinesses(string report)
    {
        var f = new CoordinationBusinessAuthorizationTests.Fixture();
        var actor = f.AddAccount(UserRole.SuperAdmin).Id;
        var authorization = new ReportAuthorization(f.Service, new BusinessBatchAuthorizationService(f.Service));
        var references = Enumerable.Range(0, 28).Select(i => new StudentReference(Guid.NewGuid(), "deal-" + i, "contact-" + i)).ToArray();
        var store = new StudentCacheServiceTests.Store();
        var now = DateTimeOffset.UtcNow;
        foreach (var item in references)
            store.Profiles[item.Id] = new StudentCrmCacheRecord(item.Id, 0, item.HubspotContactId)
            { State = "Activo", Pipeline = "pipeline", Archived = false, FirstName = item.HubspotDealId,
              DealState = StudentCacheComponentState.Available, ContactState = StudentCacheComponentState.Available,
              DealFetchedAtUtc = now, ContactFetchedAtUtc = now, PeriodRead = true, PeriodFetchedAtUtc = now };
        var directory = new Directory(references);
        var cache = new StudentCacheService(store, TimeProvider.System, TimeSpan.FromHours(8), 100);
        var reference = new References();
        var source = new ReportExportDataSource(
            new StudentRouteProgressReportService(directory, cache, authorization, new Progress(), reference, "pipeline"),
            new ActivityTrackingReportService(directory, cache, authorization, new Aggregate(new([], [], [])), reference),
            new StudentActivityResultsReportService(directory, cache, authorization, new Assignments(references), new Results(), reference, "pipeline"));
        var selection = ReportExportSelection.Create(report, ["student", "hubspotDealId"], false,
            new HashSet<string> { "student", "hubspotDealId" });
        var allowed = references.Take(27).Select(item => item.Id).ToArray();
        var result = await source.ReadAsync(actor, selection, new Dictionary<string, JsonElement>(), allowed, default);
        Assert.Equal(27, result.Rows.Count);
        Assert.DoesNotContain(result.Rows, row => Equals(row[1].Value, "deal-27"));
        Assert.Equal(allowed.Order(), result.UsedBusinessIds.Order());
    }
    private sealed class Directory(IReadOnlyList<StudentReference>? items = null) : IStudentDirectoryRepository
    {
        public Task<IReadOnlyList<StudentReference>> ListAsync(CancellationToken token) => Task.FromResult(items ?? (IReadOnlyList<StudentReference>)[]);
        public Task<StudentReference?> FindAsync(Guid id, CancellationToken token) => Task.FromResult<StudentReference?>(null);
    }
    private sealed class References : ICoordinationReferenceService
    {
        public string Protect(Guid actor, string owner) => owner;
        public string? Unprotect(Guid actor, string token) => token;
    }
    private sealed class Progress : IRouteProgressSource
    {
        public Task<IReadOnlyDictionary<Guid, RouteProgressSummary>> ReadAsync(Guid actor, IReadOnlyCollection<Guid> ids, CancellationToken token) =>
            Task.FromResult<IReadOnlyDictionary<Guid, RouteProgressSummary>>(new Dictionary<Guid, RouteProgressSummary>());
    }
    private sealed class Aggregate(ActivityTrackingReportSnapshot snapshot) : IActivityTrackingReportQuery
    {
        public Task<ActivityTrackingReportSnapshot> ReadAsync(IReadOnlyList<Guid> ids, CancellationToken token) => Task.FromResult(snapshot);
    }
    private sealed class Assignments(IReadOnlyList<StudentReference>? items = null) : IIndividualAssignmentQuery
    {
        public Task<IReadOnlyList<TrackingAssignment>> ReadAsync(IReadOnlyList<Guid> ids, CancellationToken token) =>
            Task.FromResult<IReadOnlyList<TrackingAssignment>>((items ?? []).Where(item => ids.Contains(item.Id))
                .Select(item => new TrackingAssignment(item.Id, item.Id, false, "Tipo", "Curso", "[]", "{}", null, null, null)).ToArray());
    }
    private sealed class Results : IIndividualResultsSource
    {
        public Task<IReadOnlyDictionary<Guid, IndividualResult>> ReadAsync(IReadOnlyList<Guid> ids, CancellationToken token) =>
            Task.FromResult<IReadOnlyDictionary<Guid, IndividualResult>>(ids.ToDictionary(id => id, _ => new IndividualResult(
                new("available", "pending"), new("available", "complete"), new("available", "not_completed"), new("missing"),
                new("available", []), new("available", []))));
    }
}
