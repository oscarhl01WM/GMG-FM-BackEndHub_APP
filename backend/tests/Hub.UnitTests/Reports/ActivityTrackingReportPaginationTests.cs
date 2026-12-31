using Hub.Business.ActivityTracking;
using Hub.Business.Authorization;
using Hub.Business.Reports;
using Hub.Business.Students;
using Hub.Models.Enums;
using Hub.UnitTests.Authorization;
using Hub.UnitTests.Students;
using Xunit;

namespace Hub.UnitTests.Reports;

public sealed class ActivityTrackingReportPaginationTests
{
    [Theory]
    [InlineData(10)]
    [InlineData(25)]
    [InlineData(50)]
    public async Task PaginatesAfterStableOrderingAndKeepsRequestedOutOfRangePage(int size)
    {
        var fixture = new CoordinationBusinessAuthorizationTests.Fixture();
        var actor = fixture.AddAccount(UserRole.SuperAdmin);
        var route = Guid.NewGuid(); var version = Guid.NewGuid(); var type = Guid.NewGuid();
        var activities = Enumerable.Range(0, 60).Reverse()
            .Select(index => new ReportRouteActivity(version, Guid.NewGuid(), $"Actividad {index:000}", type, "Tipo")).ToArray();
        var snapshot = new ActivityTrackingReportSnapshot([new(version, route, 1, "Ruta", true)], activities, []);
        var service = new ActivityTrackingReportService(new Directory(),
            new StudentCacheService(new StudentCacheServiceTests.Store(), TimeProvider.System, TimeSpan.FromHours(8), 50),
            new ReportAuthorization(fixture.Service, new BusinessBatchAuthorizationService(fixture.Service)), new Query(snapshot), new References());
        var first = await service.ListAsync(actor.Id, new(Period: "sin coincidencia", Page: 1, PageSize: size), default);
        var second = await service.ListAsync(actor.Id, new(Period: "sin coincidencia", Page: 2, PageSize: size), default);
        Assert.Equal(60, first.TotalRows);
        Assert.Equal((int)Math.Ceiling(60d / size), first.TotalPages);
        Assert.Equal(size, first.Items.Count);
        Assert.Equal("Actividad 000", first.Items[0].ActivityName);
        Assert.Equal($"Actividad {size:000}", second.Items[0].ActivityName);
        var beyond = await service.ListAsync(actor.Id, new(Period: "sin coincidencia", Page: 99, PageSize: size), default);
        Assert.Equal(99, beyond.Page);
        Assert.Empty(beyond.Items);
        Assert.Equal(first.TotalPages, beyond.TotalPages);
    }

    [Fact]
    public async Task ExportReturnsEveryAggregatedRowInOrderRegardlessOfPage()
    {
        var fixture = new CoordinationBusinessAuthorizationTests.Fixture();
        var actor = fixture.AddAccount(UserRole.SuperAdmin);
        var route = Guid.NewGuid(); var version = Guid.NewGuid(); var type = Guid.NewGuid();
        var activities = Enumerable.Range(0, 27).Reverse()
            .Select(index => new ReportRouteActivity(version, Guid.NewGuid(), $"Actividad {index:000}", type, "Tipo")).ToArray();
        var snapshot = new ActivityTrackingReportSnapshot([new(version, route, 1, "Ruta", true)], activities, []);
        var service = new ActivityTrackingReportService(new Directory(),
            new StudentCacheService(new StudentCacheServiceTests.Store(), TimeProvider.System, TimeSpan.FromHours(8), 50),
            new ReportAuthorization(fixture.Service, new BusinessBatchAuthorizationService(fixture.Service)), new Query(snapshot), new References());
        var page = await service.ListAsync(actor.Id, new(Page: 1, PageSize: 25), default);
        var export = await service.ListForExportAsync(actor.Id, new(Page: 2, PageSize: 25), default);
        Assert.Equal(25, page.Items.Count);
        Assert.Equal(27, export.Items.Count);
        Assert.All(export.Items, row => Assert.Equal(0, row.Assigned));
        Assert.Equal(page.Items.Select(item => item.ActivityId), export.Items.Take(25).Select(item => item.ActivityId));
    }

    private sealed class Directory : IStudentDirectoryRepository
    {
        public Task<IReadOnlyList<StudentReference>> ListAsync(CancellationToken token) => Task.FromResult<IReadOnlyList<StudentReference>>([]);
        public Task<StudentReference?> FindAsync(Guid id, CancellationToken token) => throw new NotSupportedException();
    }
    private sealed class Query(ActivityTrackingReportSnapshot snapshot) : IActivityTrackingReportQuery
    {
        public Task<ActivityTrackingReportSnapshot> ReadAsync(IReadOnlyList<Guid> ids, CancellationToken token) => Task.FromResult(snapshot);
    }
    private sealed class References : ICoordinationReferenceService
    {
        public string Protect(Guid actor, string owner) => "token-" + owner;
        public string? Unprotect(Guid actor, string token) => null;
    }
}
