using Hub.Business.ActivityTracking;
using Hub.Business.Authorization;
using Hub.Business.Reports;
using Hub.Business.Students;
using Hub.Models.Enums;
using Hub.Models.Students;
using Hub.UnitTests.Authorization;
using Hub.UnitTests.Students;
using Xunit;

namespace Hub.UnitTests.Reports;

public sealed class StudentActivityResultsFilterTests
{
    [Fact]
    public async Task FiltersCombineStatePeriodRouteAndAccentInsensitiveActivity()
    {
        var f = new Fixture();
        var active = f.Add("Activo", "2025", "Formación", true);
        var historic = f.Add("Egresado", "2024", "Formación", true);
        f.Add("Egresado", "2025", "Otro", false);
        var first = await f.Read(new());
        Assert.Equal(active.AssignmentId, Assert.Single(first.Items).RowId);
        var page = await f.Read(new() { BusinessState = "all", Period = "2024", Activity = "formacion",
            Route = "ref:" + historic.RouteVersionId });
        Assert.Equal(historic.AssignmentId, Assert.Single(page.Items).RowId);
        Assert.Equal(1, page.TotalItems);
    }
    [Fact]
    public async Task PaginatesAfterFormingRowsAndClampsOutOfRange()
    {
        var f = new Fixture();
        for (var i = 0; i < 26; i++) f.Add("Activo", "2025", "Curso", false);
        var first = await f.Read(new() { Page = 1, PageSize = 10 });
        var last = await f.Read(new() { Page = 99, PageSize = 10 });
        Assert.Equal(26, first.TotalItems);
        Assert.Equal(3, first.TotalPages);
        Assert.Equal(3, last.Page);
        Assert.True(last.PageAdjusted);
        Assert.Equal(6, last.Items.Count);
        Assert.Empty(first.Items.Select(x => x.RowId).Intersect(last.Items.Select(x => x.RowId)));
    }
    [Fact]
    public async Task UnknownRouteAndCoordinatorReferencesCannotBroadenSelection()
    {
        var f = new Fixture(); f.Add("Activo", "2025", "Curso", true);
        await Assert.ThrowsAsync<TrackingReferenceStaleException>(() => f.Read(new() { Route = "ref:" + Guid.NewGuid() }));
        await Assert.ThrowsAsync<TrackingReferenceStaleException>(() => f.Read(new() { Coordination = "ref:unknown" }));
    }
    [Fact]
    public async Task UnavailableRouteDoesNotBecomeAStaleSelectionOrFalseEmpty()
    {
        var f = new Fixture();
        f.AddUnavailableRoute();
        await Assert.ThrowsAsync<StudentCacheUnavailableException>(() => f.Read(new() { Route = "ref:" + Guid.NewGuid() }));
        var withoutRoute = await f.Read(new() { Route = "none" });
        Assert.Empty(withoutRoute.Items);
        Assert.True(withoutRoute.DataStatus.Partial);
    }
    [Fact]
    public async Task FetchesValuesOnlyForFilteredPageAfterCountingAllRows()
    {
        var f = new Fixture();
        for (var i = 0; i < 26; i++) f.Add("Activo", "2025", "Curso", false);
        var page = await f.Read(new() { Page = 2, PageSize = 10 });
        Assert.Equal(26, page.TotalItems);
        Assert.Equal(10, f.ResultSource.LastIds!.Length);
        Assert.Equal(page.Items.Select(item => item.RowId).Order(), f.ResultSource.LastIds.Order());
    }
    [Fact]
    public async Task SearchNormalizesAccentsWithoutEquatingEnyeAndN()
    {
        var f = new Fixture();
        var accented = f.Add("Activo", "2025", "Niño", false);
        f.Add("Activo", "2025", "Nino", false);
        var exactEnye = await f.Read(new() { Activity = "niño" });
        Assert.Equal(accented.AssignmentId, Assert.Single(exactEnye.Items).RowId);
        Assert.Single((await f.Read(new() { Activity = "nino" })).Items);
    }
    [Fact]
    public async Task WithoutRouteExcludesRoutesAndInvalidPageSizeIsRejected()
    {
        var f = new Fixture();
        var direct = f.Add("Activo", "2025", "Curso", false);
        f.Add("Activo", "2025", "Curso", true);
        var page = await f.Read(new() { Route = "none" });
        Assert.Equal(direct.AssignmentId, Assert.Single(page.Items).RowId);
        await Assert.ThrowsAsync<ArgumentException>(() => f.Read(new() { PageSize = 20 }));
    }
    [Fact]
    public async Task ConfiguredPipelineExcludesStaleProfilesAndMarksResultsPartial()
    {
        var f = new Fixture();
        var current = f.Add("Activo", "2025", "Curso", true, "current");
        var stale = f.Add("Activo", "2024", "Curso", true, "previous");
        var page = await f.Read(new(), "current");
        Assert.Equal(current.AssignmentId, Assert.Single(page.Items).RowId);
        Assert.True(page.DataStatus.Partial);
        Assert.DoesNotContain(page.Filters.Periods, option => option.Value == "2024");
        Assert.DoesNotContain(page.Filters.Routes, option => option.Value == "ref:" + stale.RouteVersionId);
        Assert.Equal(new[] { current.AssignmentId }, f.ResultSource.LastIds);
    }

    [Fact]
    public async Task PreviouslyExcludedBusinessInCurrentPipelineMarksResultsPartial()
    {
        var f = new Fixture();
        var current = f.Add("Activo", "2025", "Curso", false, "current");
        var outdated = f.Add("Activo", "2024", "Curso", false, "current");
        f.MarkExcluded(outdated);
        var page = await f.Read(new(), "current");
        Assert.Equal(current.AssignmentId, Assert.Single(page.Items).RowId);
        Assert.True(page.DataStatus.Partial);
        Assert.DoesNotContain(page.Filters.Periods, option => option.Value == "2024");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task MissingConfiguredPipelineDoesNotReturnResults(string? pipelineId)
    {
        var f = new Fixture();
        f.Add("Activo", "2025", "Curso", false);
        await Assert.ThrowsAsync<StudentCacheUnavailableException>(() => f.Read(new(), pipelineId));
        Assert.Null(f.ResultSource.LastIds);
    }

    [Fact]
    public async Task ExportFetchesResultsForEveryFilteredRowAcrossPages()
    {
        var f = new Fixture();
        for (var i = 0; i < 27; i++) f.Add("Activo", "2025", "Curso", false);
        f.Add("Egresado", "2024", "Otro", false);
        var page = await f.Read(new() { Page = 1, PageSize = 25 });
        f.ResultSource.Batches.Clear();
        var export = await f.Export(new() { Page = 2, PageSize = 25 });
        Assert.Equal(25, page.Items.Count);
        Assert.Equal(27, export.Items.Count);
        Assert.Equal(new[] { 25, 2 }, f.ResultSource.Batches.Select(batch => batch.Length));
        Assert.Equal(export.Items.Select(item => item.RowId).Order(), f.ResultSource.Batches.SelectMany(batch => batch).Order());
        Assert.Equal(page.Items.Select(item => item.RowId), export.Items.Take(25).Select(item => item.RowId));
    }

    [Fact]
    public async Task ExportDetectsUnavailableResultsOutsideTheDisplayedPage()
    {
        var f = new Fixture();
        var ids = Enumerable.Range(0, 27).Select(_ => f.Add("Activo", "2025", "Curso", false).AssignmentId).ToArray();
        var page = await f.Read(new() { Page = 1, PageSize = 25 });
        f.ResultSource.MissingId = ids.Except(page.Items.Select(item => item.RowId)).First();
        var export = await f.Export(new() { Page = 1, PageSize = 25 });
        Assert.True(export.DataStatus.Partial);
        Assert.Equal(27, export.Items.Count);
        Assert.Equal("unavailable", Assert.Single(export.Items, item => item.RowId == f.ResultSource.MissingId).Result.State);
    }

    [Fact]
    public async Task ExportPropagatesResultSourceFailuresRatherThanWritingPartialData()
    {
        var f = new Fixture();
        f.Add("Activo", "2025", "Curso", false);
        f.ResultSource.Fail = true;
        Assert.True((await f.Read(new())).DataStatus.Partial);
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Export(new()));
    }

    [Fact]
    public async Task IncludesExistingProfileIdentityFieldsForAuthorizedBusiness()
    {
        var f = new Fixture();
        var assignment = f.Add("Activo", "2025", "Curso", false);
        f.SetIdentity(assignment.StudentId);
        var row = Assert.Single((await f.Read(new())).Items);
        Assert.Equal("Ana", row.FirstName?.Value);
        Assert.Equal("Pérez", row.LastName?.Value);
        Assert.Equal("ana@example.invalid", row.Email?.Value);
        Assert.Equal("88889999", row.Phone?.Value);
        Assert.Equal(assignment.StudentId.ToString(), row.LocalStudentId?.Value);
        Assert.Equal(assignment.StudentId.ToString(), row.HubspotDealId?.Value);
        Assert.Equal(assignment.StudentId.ToString(), row.HubspotContactId?.Value);
        Assert.Equal("0", row.AssociationGeneration?.Value);
        Assert.Equal("pipeline", row.Pipeline?.Value);
    }

    private sealed class Fixture
    {
        private readonly CoordinationBusinessAuthorizationTests.Fixture accounts = new();
        private readonly Guid actor;
        private readonly List<StudentReference> references = [];
        private readonly StudentCacheServiceTests.Store store = new();
        private readonly List<TrackingAssignment> rows = [];
        public Results ResultSource { get; } = new();
        public Fixture() { actor = accounts.AddAccount(UserRole.Coordination).Id; }
        public TrackingAssignment Add(string state, string period, string activity, bool route, string pipeline = "pipeline")
        {
            var id = Guid.NewGuid(); var reference = new StudentReference(id, id.ToString(), id.ToString()); references.Add(reference);
            var now = DateTimeOffset.UtcNow;
            store.Profiles[id] = new StudentCrmCacheRecord(id, 0, reference.HubspotContactId)
            { State = state, Pipeline = pipeline, Archived = false, FirstName = id.ToString(), Period = period,
              DealState = StudentCacheComponentState.Available, DealFetchedAtUtc = now,
              ContactState = StudentCacheComponentState.Available, ContactFetchedAtUtc = now,
              PeriodRead = true, PeriodFetchedAtUtc = now };
            var row = new TrackingAssignment(Guid.NewGuid(), id, false, "Tipo", activity, "[]", "{}",
                route ? Guid.NewGuid() : null, route ? "Ruta" : null, route ? 1 : null);
            rows.Add(row); return row;
        }
        public void SetIdentity(Guid id)
        {
            store.Profiles[id].FirstName = "Ana";
            store.Profiles[id].LastName = "Pérez";
            store.Profiles[id].Email = "ana@example.invalid";
            store.Profiles[id].Phone = "88889999";
        }
        public void MarkExcluded(TrackingAssignment row) => store.Profiles[row.StudentId].DealState = StudentCacheComponentState.Excluded;
        public void AddUnavailableRoute()
        {
            var row = Add("Activo", "2025", "Curso", false);
            rows[^1] = row with { RouteUnavailable = true };
        }
        public Task<StudentActivityResultsPage> Read(StudentActivityResultsRequest request, string? pipelineId = "pipeline") => new StudentActivityResultsReportService(
            new Directory(references), new StudentCacheService(store, TimeProvider.System, TimeSpan.FromHours(8), 100),
            new ReportAuthorization(accounts.Service, new BusinessBatchAuthorizationService(accounts.Service)),
            new Query(rows), ResultSource, new References(), pipelineId).ListAsync(actor, request, default);
        public Task<StudentActivityResultsPage> Export(StudentActivityResultsRequest request) => new StudentActivityResultsReportService(
            new Directory(references), new StudentCacheService(store, TimeProvider.System, TimeSpan.FromHours(8), 100),
            new ReportAuthorization(accounts.Service, new BusinessBatchAuthorizationService(accounts.Service)),
            new Query(rows), ResultSource, new References(), "pipeline").ListForExportAsync(actor, request, default);
    }
    private sealed class Directory(IReadOnlyList<StudentReference> refs) : IStudentDirectoryRepository
    {
        public Task<IReadOnlyList<StudentReference>> ListAsync(CancellationToken token) => Task.FromResult(refs);
        public Task<StudentReference?> FindAsync(Guid id, CancellationToken token) => throw new NotSupportedException();
    }
    private sealed class Query(IReadOnlyList<TrackingAssignment> rows) : IIndividualAssignmentQuery
    {
        public Task<IReadOnlyList<TrackingAssignment>> ReadAsync(IReadOnlyList<Guid> ids, CancellationToken token) => Task.FromResult<IReadOnlyList<TrackingAssignment>>(rows.Where(row => ids.Contains(row.StudentId)).ToArray());
    }
    public sealed class Results : IIndividualResultsSource
    {
        public Guid[]? LastIds { get; private set; }
        public List<Guid[]> Batches { get; } = [];
        public bool Fail { get; set; }
        public Guid? MissingId { get; set; }
        public Task<IReadOnlyDictionary<Guid, IndividualResult>> ReadAsync(IReadOnlyList<Guid> ids, CancellationToken token)
        {
            LastIds = ids.ToArray();
            Batches.Add(LastIds);
            if (Fail) throw new InvalidOperationException("Falla sintética");
            return Task.FromResult<IReadOnlyDictionary<Guid, IndividualResult>>(ids.Where(x => x != MissingId).ToDictionary(x => x, _ => new IndividualResult(
                new("available", "pending"), new("available", "complete"), new("available", "not_completed"), new("missing"),
                new("available", []), new("available", []))));
        }
    }
    private sealed class References : ICoordinationReferenceService
    {
        public string Protect(Guid actor, string owner) => owner;
        public string? Unprotect(Guid actor, string token) => null;
    }
}
