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

public sealed class StudentRouteProgressReportServiceTests
{
    [Fact]
    public async Task IncludesBusinessesWithoutActivitiesAndFiltersHistoricalPeriods()
    {
        var f = new Fixture();
        var first = f.Add("Activo", "2025", "Ana");
        var second = f.Add("Egresado", "2024", "Ana");
        var active = await f.Read(new());
        Assert.Equal(first, Assert.Single(active.Items).RowId);
        Assert.Equal("no_route", active.Items[0].CurrentRoute.Status);
        var historical = await f.Read(new() { BusinessState = "all", Period = "2024" });
        Assert.Equal(second, Assert.Single(historical.Items).RowId);
        Assert.Equal(0, historical.Items[0].RouteProgress.Percentage);
    }

    [Fact]
    public async Task IndeterminateTrackingIsPartialNotAConfirmedEmptyResult()
    {
        var f = new Fixture();
        f.Add("Activo", "2025", "Ana", unavailable: true);
        var page = await f.Read(new() { TrackingStatus = "green" });
        Assert.Empty(page.Items);
        Assert.True(page.DataStatus.Partial);
        Assert.True(page.DataStatus.TrackingFilterPartial);
        Assert.True(page.DataStatus.ResultsPartial);
    }

    [Fact]
    public async Task ConfirmedFalseDiscardsCandidateEvenIfAnotherFilterIsUnknown()
    {
        var f = new Fixture();
        f.Add("Activo", "2025", "Ana", unavailable: true);
        var page = await f.Read(new() { BusinessState = "Egresado", TrackingStatus = "green" });
        Assert.Empty(page.Items);
        Assert.False(page.DataStatus.TrackingFilterPartial);
    }

    [Fact]
    public async Task UnavailableRouteForExcludedBusinessOnlyMakesOptionsPartial()
    {
        var f = new Fixture();
        f.Add("Activo", "2025", "Ana", unavailable: true);
        var page = await f.Read(new() { BusinessState = "Egresado" });
        Assert.Empty(page.Items);
        Assert.True(page.DataStatus.Partial);
        Assert.True(page.DataStatus.RouteOptionsPartial);
        Assert.False(page.DataStatus.ResultsPartial);
    }

    [Fact]
    public async Task InvalidPageSizeAndUnknownTrackingStatusAreRejected()
    {
        var f = new Fixture();
        await Assert.ThrowsAsync<ArgumentException>(() => f.Read(new() { PageSize = 20 }));
        await Assert.ThrowsAsync<ArgumentException>(() => f.Read(new() { TrackingStatus = "unavailable" }));
    }

    [Fact]
    public async Task DistinctBusinessesSharingAContactRemainSeparate()
    {
        var f = new Fixture();
        var first = f.Add("Activo", "2025", "Ana", contact: "shared");
        var second = f.Add("Egresado", "2024", "Ana", contact: "shared");
        var page = await f.Read(new() { BusinessState = "all" });
        Assert.Equal(2, page.TotalItems);
        Assert.Contains(page.Items, x => x.RowId == first);
        Assert.Contains(page.Items, x => x.RowId == second);
    }

    [Fact]
    public async Task PaginationIsAppliedAfterFilteringAndClamped()
    {
        var f = new Fixture();
        for (var i = 0; i < 26; i++) f.Add("Activo", "2025", "Persona " + i);
        f.Add("Egresado", "2024", "Otra");
        var page = await f.Read(new() { Period = "2025", Page = 99, PageSize = 10 });
        Assert.Equal(26, page.TotalItems);
        Assert.Equal(3, page.Page);
        Assert.Equal(6, page.Items.Count);
        Assert.True(page.PageAdjusted);
    }

    [Fact]
    public async Task IdenticalCoordinationNamesRemainDistinctByReference()
    {
        var f = new Fixture();
        var first = f.Add("Activo", "2025", "Uno", owner: "one");
        f.Add("Activo", "2025", "Dos", owner: "two");
        var page = await f.Read(new() { Coordination = "ref:one" });
        Assert.Equal(first, Assert.Single(page.Items).RowId);
        Assert.Equal(2, page.Filters.Coordinations.Count);
        Assert.All(page.Filters.Coordinations, option => Assert.Equal("Mismo nombre", option.Label));
        Assert.Equal(2, page.Filters.Coordinations.Select(x => x.Value).Distinct().Count());
    }

    [Fact]
    public async Task RouteAndTrackingFiltersApplyToCurrentRouteVersion()
    {
        var f = new Fixture();
        var match = f.Add("Activo", "2025", "Ana");
        var version = f.SetRoute(match);
        f.Add("Activo", "2025", "Otra");
        var page = await f.Read(new() { Route = "ref:" + version, TrackingStatus = "green" });
        var item = Assert.Single(page.Items);
        Assert.Equal(match, item.RowId);
        Assert.Equal(50, item.RouteProgress.Percentage);
        Assert.Contains(page.Filters.Routes, x => x.Value == "ref:" + version);
    }

    [Fact]
    public async Task ConfirmedArchivedBusinessIsExcluded()
    {
        var f = new Fixture();
        var id = f.Add("Activo", "2025", "Archivado");
        f.MarkArchived(id);
        var page = await f.Read(new());
        Assert.Empty(page.Items);
    }

    [Fact]
    public async Task RevokedAuthorizationAtIndicatorReadFailsClosed()
    {
        var f = new Fixture();
        f.Add("Activo", "2025", "Ana");
        f.DenyProgress();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Read(new()));
    }

    [Fact]
    public async Task ExportReturnsEveryFilteredBusinessRegardlessOfRequestedPage()
    {
        var f = new Fixture();
        for (var i = 0; i < 27; i++) f.Add("Activo", "2025", $"Persona {i:000}");
        f.Add("Egresado", "2024", "Otro");
        var page = await f.Read(new() { Period = "2025", Page = 1, PageSize = 25 });
        var export = await f.Export(new() { Period = "2025", Page = 2, PageSize = 25 });
        Assert.Equal(25, page.Items.Count);
        Assert.Equal(27, export.Items.Count);
        Assert.Equal(27, export.Items.Select(item => item.RowId).Distinct().Count());
        Assert.Equal(page.Items.Select(item => item.RowId), export.Items.Take(25).Select(item => item.RowId));
    }

    [Fact]
    public async Task ExportPropagatesIndicatorSourceFailure()
    {
        var f = new Fixture();
        f.Add("Activo", "2025", "Ana");
        f.FailProgress();
        Assert.Single((await f.Read(new())).Items);
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Export(new()));
    }

    [Fact]
    public async Task ExportNeverReadsABusinessOutsideTheAuthorizedSet()
    {
        var f = new Fixture();
        var allowed = f.Add("Activo", "2025", "Ana");
        f.Add("Activo", "2025", "Otro");
        var result = await f.ExportOnly(new HashSet<Guid> { allowed });
        Assert.Equal(allowed, Assert.Single(result.Items).RowId);
    }

    [Fact]
    public async Task IncludesExistingProfileIdentityFieldsForAuthorizedBusiness()
    {
        var f = new Fixture();
        var id = f.Add("Activo", "2025", "Ana");
        f.SetIdentity(id);
        var row = Assert.Single((await f.Read(new())).Items);
        Assert.Equal("Ana", row.FirstName?.Value);
        Assert.Equal("Pérez", row.LastName?.Value);
        Assert.Equal("ana@example.invalid", row.Email?.Value);
        Assert.Equal("88889999", row.Phone?.Value);
        Assert.Equal(id.ToString(), row.LocalStudentId?.Value);
        Assert.Equal(id.ToString(), row.HubspotDealId?.Value);
        Assert.Equal(id.ToString(), row.HubspotContactId?.Value);
        Assert.Equal("0", row.AssociationGeneration?.Value);
        Assert.Equal("pipeline", row.Pipeline?.Value);
    }

    [Fact]
    public async Task ReadsRouteProgressInSmallBatchesForLargeReports()
    {
        var f = new Fixture();
        for (var i = 0; i < 57; i++) f.Add("Activo", "2025", "Persona " + i);
        var result = await f.Export(new());
        Assert.Equal(57, result.Items.Count);
        Assert.Equal(new[] { 25, 25, 7 }, f.BatchSizes);
    }

    private sealed class Fixture
    {
        private readonly CoordinationBusinessAuthorizationTests.Fixture accounts = new();
        private readonly Guid actor;
        private bool denyProgress;
        private bool failProgress;
        public List<int> BatchSizes { get; } = [];
        private readonly List<StudentReference> references = [];
        private readonly StudentCacheServiceTests.Store store = new();
        private readonly Dictionary<Guid, RouteProgressSummary> summaries = [];
        public Fixture() => actor = accounts.AddAccount(UserRole.SuperAdmin).Id;
        public Guid Add(string state, string period, string name, bool unavailable = false, string? contact = null, string? owner = null)
        {
            var id = Guid.NewGuid();
            var reference = new StudentReference(id, id.ToString(), contact ?? id.ToString());
            references.Add(reference);
            var now = DateTimeOffset.UtcNow;
            store.Profiles[id] = new StudentCrmCacheRecord(id, 0, reference.HubspotContactId)
            {
                State = state, Pipeline = "pipeline", Archived = false, FirstName = name, Period = period, CoordinatorId = owner,
                DealState = StudentCacheComponentState.Available, DealFetchedAtUtc = now,
                ContactState = StudentCacheComponentState.Available, ContactFetchedAtUtc = now,
                PeriodRead = true, PeriodFetchedAtUtc = now
            };
            if (owner is not null) store.Owners[owner] = new StudentCrmOwnerCacheRecord
            { OwnerId = owner, Name = "Mismo nombre", State = StudentCacheComponentState.Available, FetchedAtUtc = now };
            summaries[id] = unavailable
                ? new(new("unavailable", null, null, null), "unavailable", new("unavailable", null))
                : new(new("no_route", null, null, 0), "no_route", new("no_route", null));
            return id;
        }
        public void DenyProgress() => denyProgress = true;
        public void FailProgress() => failProgress = true;
        public void MarkArchived(Guid id) => store.Profiles[id].Archived = true;
        public void SetIdentity(Guid id)
        {
            store.Profiles[id].LastName = "Pérez";
            store.Profiles[id].Email = "ana@example.invalid";
            store.Profiles[id].Phone = "88889999";
        }
        public Guid SetRoute(Guid id)
        {
            var version = Guid.NewGuid();
            summaries[id] = new(new("available", 1, 2, 50), "green", new("available", "Ruta", version, 1));
            return version;
        }
        public Task<StudentRouteProgressPage> Read(StudentRouteProgressRequest request) => new StudentRouteProgressReportService(
            new Directory(references), new StudentCacheService(store, TimeProvider.System, TimeSpan.FromHours(8), 100),
            new ReportAuthorization(accounts.Service, new BusinessBatchAuthorizationService(accounts.Service)),
            new Progress(summaries, denyProgress, failProgress, BatchSizes), new References(), "pipeline").ListAsync(actor, request, default);
        public Task<StudentRouteProgressPage> Export(StudentRouteProgressRequest request) => new StudentRouteProgressReportService(
            new Directory(references), new StudentCacheService(store, TimeProvider.System, TimeSpan.FromHours(8), 100),
            new ReportAuthorization(accounts.Service, new BusinessBatchAuthorizationService(accounts.Service)),
            new Progress(summaries, denyProgress, failProgress, BatchSizes), new References(), "pipeline").ListForExportAsync(actor, request, default);
        public Task<StudentRouteProgressPage> ExportOnly(IReadOnlySet<Guid> allowed) => new StudentRouteProgressReportService(
            new Directory(references), new StudentCacheService(store, TimeProvider.System, TimeSpan.FromHours(8), 100),
            new ReportAuthorization(accounts.Service, new BusinessBatchAuthorizationService(accounts.Service)),
            new Progress(summaries, denyProgress, failProgress, BatchSizes), new References(), "pipeline").ListForExportAsync(actor, new(), allowed, default);
    }
    private sealed class Directory(IReadOnlyList<StudentReference> references) : IStudentDirectoryRepository
    {
        public Task<IReadOnlyList<StudentReference>> ListAsync(CancellationToken token) => Task.FromResult(references);
        public Task<StudentReference?> FindAsync(Guid id, CancellationToken token) => throw new NotSupportedException();
    }
    private sealed class Progress(IReadOnlyDictionary<Guid, RouteProgressSummary> values, bool deny, bool fail, List<int> batches) : IRouteProgressSource
    {
        public Task<IReadOnlyDictionary<Guid, RouteProgressSummary>> ReadAsync(Guid actorId, IReadOnlyCollection<Guid> ids, CancellationToken token)
        {
            batches.Add(ids.Count);
            return deny ? throw new UnauthorizedAccessException() : fail ? throw new InvalidOperationException("Falla sintética") : Task.FromResult<IReadOnlyDictionary<Guid, RouteProgressSummary>>(values.Where(x => ids.Contains(x.Key)).ToDictionary(x => x.Key, x => x.Value));
        }
    }
    private sealed class References : ICoordinationReferenceService
    {
        public string Protect(Guid actor, string owner) => owner;
        public string? Unprotect(Guid actor, string token) => token;
    }
}
