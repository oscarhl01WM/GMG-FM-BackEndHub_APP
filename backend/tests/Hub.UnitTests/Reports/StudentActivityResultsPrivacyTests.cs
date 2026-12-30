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

public sealed class StudentActivityResultsPrivacyTests
{
    [Theory]
    [InlineData("one")]
    [InlineData("two")]
    public async Task IdenticalLabelsRemainDistinctAndEachReferenceFiltersItsOwnBusiness(string selected)
    {
        var accounts = new CoordinationBusinessAuthorizationTests.Fixture();
        var actor = accounts.AddAccount(UserRole.Coordination);
        var refs = new[] { new StudentReference(Guid.NewGuid(), "deal-one", "contact-one"),
            new StudentReference(Guid.NewGuid(), "deal-two", "contact-two") };
        var store = new StudentCacheServiceTests.Store();
        var now = DateTimeOffset.UtcNow;
        for (var i = 0; i < refs.Length; i++)
        {
            var owner = i == 0 ? "one" : "two";
            store.Profiles[refs[i].Id] = new StudentCrmCacheRecord(refs[i].Id, 0, refs[i].HubspotContactId)
            { State = "Activo", Pipeline = "pipeline", Archived = false, FirstName = owner,
              CoordinatorId = owner, DealState = StudentCacheComponentState.Available, DealFetchedAtUtc = now,
              ContactState = StudentCacheComponentState.Available, ContactFetchedAtUtc = now,
              PeriodRead = true, PeriodFetchedAtUtc = now };
            store.Owners[owner] = new StudentCrmOwnerCacheRecord
            { OwnerId = owner, Name = "Nombre igual", State = StudentCacheComponentState.Available, FetchedAtUtc = now };
        }
        var service = new StudentActivityResultsReportService(new Directory(refs),
            new StudentCacheService(store, TimeProvider.System, TimeSpan.FromHours(8), 100),
            new ReportAuthorization(accounts.Service, new BusinessBatchAuthorizationService(accounts.Service)),
            new Query(refs), new Results(), new References(), "pipeline");
        var page = await service.ListAsync(actor.Id, new() { Coordination = "ref:token-" + selected }, default);
        Assert.Equal(2, page.Filters.Coordinations.Count);
        Assert.All(page.Filters.Coordinations, option => Assert.Equal("Nombre igual", option.Label));
        Assert.Equal(2, page.Filters.Coordinations.Select(option => option.Value).Distinct().Count());
        Assert.Equal(selected, Assert.Single(page.Items).Student.Value);
        Assert.Equal("ref:token-" + selected, page.SelectedCoordination);
    }
    private sealed class Directory(IReadOnlyList<StudentReference> refs) : IStudentDirectoryRepository
    {
        public Task<IReadOnlyList<StudentReference>> ListAsync(CancellationToken token) => Task.FromResult(refs);
        public Task<StudentReference?> FindAsync(Guid id, CancellationToken token) => throw new NotSupportedException();
    }
    private sealed class Query(IReadOnlyList<StudentReference> refs) : IIndividualAssignmentQuery
    {
        public Task<IReadOnlyList<TrackingAssignment>> ReadAsync(IReadOnlyList<Guid> ids, CancellationToken token) =>
            Task.FromResult<IReadOnlyList<TrackingAssignment>>(refs.Where(x => ids.Contains(x.Id))
                .Select(x => new TrackingAssignment(x.Id, x.Id, false, "Tipo", "Curso", "[]", "{}", null, null, null)).ToArray());
    }
    private sealed class Results : IIndividualResultsSource
    {
        public Task<IReadOnlyDictionary<Guid, IndividualResult>> ReadAsync(IReadOnlyList<Guid> ids, CancellationToken token) =>
            Task.FromResult<IReadOnlyDictionary<Guid, IndividualResult>>(ids.ToDictionary(x => x, _ => new IndividualResult(
                new("available", "pending"), new("available", "complete"), new("available", "not_completed"), new("missing"),
                new("available", []), new("available", []))));
    }
    private sealed class References : ICoordinationReferenceService
    {
        public string Protect(Guid actor, string owner) => "token-" + owner;
        public string? Unprotect(Guid actor, string token) => token.StartsWith("token-", StringComparison.Ordinal) ? token[6..] : null;
    }
}
