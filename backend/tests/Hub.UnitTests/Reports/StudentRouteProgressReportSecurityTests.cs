using System.Text.Json;
using Hub.Api.ActivityTracking;
using Hub.Business.ActivityTracking;
using Hub.Business.Authorization;
using Hub.Business.Reports;
using Hub.Business.RouteAssignments;
using Hub.Business.Students;
using Hub.Models.Enums;
using Hub.Models.Students;
using Hub.UnitTests.Authorization;
using Hub.UnitTests.Students;
using Microsoft.AspNetCore.DataProtection;
using Xunit;

namespace Hub.UnitTests.Reports;

public sealed class StudentRouteProgressReportSecurityTests
{
    [Fact]
    public async Task AnotherActorsCoordinationReferenceCannotSelectOrExposeResults()
    {
        var f = new Fixture();
        var token = f.References.Protect(Guid.NewGuid(), "owner");
        await Assert.ThrowsAsync<TrackingReferenceStaleException>(() =>
            f.Service.ListAsync(f.Actor, new() { Coordination = "ref:" + token }, default));
    }

    [Fact]
    public async Task ResultsContainOnlyAuthorizedSummaryAndNoIndividualGrades()
    {
        var f = new Fixture();
        var page = await f.Service.ListAsync(f.Actor, new(), default);
        Assert.Single(page.Items);
        Assert.Equal(1, page.TotalItems);
        Assert.Single(page.Filters.Coordinations);
        var json = JsonSerializer.Serialize(page);
        Assert.DoesNotContain("owner", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("criterion", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("grade", json, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class Fixture
    {
        public Guid Actor { get; }
        public CoordinationReferenceService References { get; } = new(new EphemeralDataProtectionProvider());
        public StudentRouteProgressReportService Service { get; }
        public Fixture()
        {
            var accounts = new CoordinationBusinessAuthorizationTests.Fixture();
            Actor = accounts.AddAccount(UserRole.Coordination).Id;
            var student = new StudentReference(Guid.NewGuid(), "deal", "contact");
            var now = DateTimeOffset.UtcNow;
            var store = new StudentCacheServiceTests.Store();
            store.Profiles[student.Id] = new StudentCrmCacheRecord(student.Id, 0, student.HubspotContactId)
            {
                State = "Activo", Pipeline = "pipeline", Archived = false, FirstName = "Estudiante",
                CoordinatorId = "owner", DealState = StudentCacheComponentState.Available, DealFetchedAtUtc = now,
                ContactState = StudentCacheComponentState.Available, ContactFetchedAtUtc = now,
                PeriodRead = true, PeriodFetchedAtUtc = now
            };
            store.Owners["owner"] = new StudentCrmOwnerCacheRecord {
                OwnerId = "owner", Name = "Coordinación", State = StudentCacheComponentState.Available, FetchedAtUtc = now
            };
            Service = new(new Directory(student), new StudentCacheService(store, TimeProvider.System, TimeSpan.FromHours(8), 100),
                new ReportAuthorization(accounts.Service, new BusinessBatchAuthorizationService(accounts.Service)),
                new Progress(), References, "pipeline");
        }
    }
    private sealed class Directory(StudentReference student) : IStudentDirectoryRepository
    {
        public Task<IReadOnlyList<StudentReference>> ListAsync(CancellationToken token) => Task.FromResult<IReadOnlyList<StudentReference>>([student]);
        public Task<StudentReference?> FindAsync(Guid id, CancellationToken token) => throw new NotSupportedException();
    }
    private sealed class Progress : IRouteProgressSource
    {
        public Task<IReadOnlyDictionary<Guid, RouteProgressSummary>> ReadAsync(Guid actorId, IReadOnlyCollection<Guid> ids, CancellationToken token) =>
            Task.FromResult<IReadOnlyDictionary<Guid, RouteProgressSummary>>(ids.ToDictionary(id => id, _ =>
                new RouteProgressSummary(new("no_route", null, null, 0), "no_route", new("no_route", null))));
    }
}
