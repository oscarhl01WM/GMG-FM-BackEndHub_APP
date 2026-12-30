using Hub.Api.Controllers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;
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

public sealed class StudentActivityResultsAuthorizationTests
{
    [Fact]
    public async Task MissingActorIsRejectedBeforeDirectoryOrCache()
    {
        var accounts = new CoordinationBusinessAuthorizationTests.Fixture();
        var directory = new Directory([]);
        var store = new StudentCacheServiceTests.Store();
        var query = new Query();
        var service = Create(accounts, directory, store, query);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ListAsync(Guid.Empty, new(), default));
        Assert.False(directory.Called);
        Assert.Equal(0, store.ProfileReadCalls);
        Assert.Null(query.Ids);
    }

    [Theory]
    [InlineData(UserRole.SuperAdmin)]
    [InlineData(UserRole.Coordination)]
    public async Task BothRolesReadOnlyAuthorizedBusinesses(UserRole role)
    {
        var accounts = new CoordinationBusinessAuthorizationTests.Fixture();
        var actor = accounts.AddAccount(role);
        var reference = new StudentReference(Guid.NewGuid(), "deal", "contact");
        var now = DateTimeOffset.UtcNow;
        var store = new StudentCacheServiceTests.Store();
        store.Profiles[reference.Id] = new StudentCrmCacheRecord(reference.Id, 0, "contact")
        {
            State = "Egresado", Pipeline = "pipeline", Archived = false,
            DealState = StudentCacheComponentState.Available, DealFetchedAtUtc = now,
            ContactState = StudentCacheComponentState.Available, ContactFetchedAtUtc = now,
            PeriodRead = true, PeriodFetchedAtUtc = now
        };
        var query = new Query();
        var service = Create(accounts, new Directory([reference]), store, query);
        var result = await service.ListAsync(actor.Id, new() { BusinessState = "all" }, default);
        Assert.Equal(new[] { reference.Id }, query.Ids);
        Assert.Empty(result.Items);
        Assert.Equal(0, result.TotalItems);
    }

    [Fact]
    public async Task DeactivatedActorCannotObtainCachedResults()
    {
        var accounts = new CoordinationBusinessAuthorizationTests.Fixture();
        var actor = accounts.AddAccount(UserRole.SuperAdmin);
        actor.Status = UserAccountStatus.Deactivated;
        var store = new StudentCacheServiceTests.Store();
        var query = new Query();
        var service = Create(accounts, new Directory([]), store, query);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ListAsync(actor.Id, new(), default));
        Assert.Equal(0, store.ProfileReadCalls);
        Assert.Null(query.Ids);
    }

    [Fact]
    public async Task AuthorizedRequestReturnsReportWithoutFeatureConfiguration()
    {
        var accounts = new CoordinationBusinessAuthorizationTests.Fixture();
        var actor = accounts.AddAccount(UserRole.SuperAdmin);
        var directory = new Directory([]);
        var service = Create(accounts, directory, new StudentCacheServiceTests.Store(), new Query());
        var controller = new StudentActivityResultsReportController(service)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim(ClaimTypes.NameIdentifier, actor.Id.ToString())], "test")) }
            }
        };
        var result = await controller.Get(new StudentActivityResultsRequest(), default);
        var page = Assert.IsType<StudentActivityResultsPage>(Assert.IsType<OkObjectResult>(result).Value);
        Assert.Empty(page.Items);
        Assert.True(directory.Called);
    }

    private static StudentActivityResultsReportService Create(CoordinationBusinessAuthorizationTests.Fixture accounts,
        Directory directory, StudentCacheServiceTests.Store store, Query query) => new(directory,
            new StudentCacheService(store, TimeProvider.System, TimeSpan.FromHours(8), 100),
            new ReportAuthorization(accounts.Service, new BusinessBatchAuthorizationService(accounts.Service)),
            query, new Results(), new References(), "pipeline");

    private sealed class Directory(IReadOnlyList<StudentReference> references) : IStudentDirectoryRepository
    {
        public bool Called { get; private set; }
        public Task<IReadOnlyList<StudentReference>> ListAsync(CancellationToken token) { Called = true; return Task.FromResult(references); }
        public Task<StudentReference?> FindAsync(Guid id, CancellationToken token) => throw new NotSupportedException();
    }
    private sealed class Query : IIndividualAssignmentQuery
    {
        public Guid[]? Ids { get; private set; }
        public Task<IReadOnlyList<TrackingAssignment>> ReadAsync(IReadOnlyList<Guid> ids, CancellationToken token)
        { Ids = ids.ToArray(); return Task.FromResult<IReadOnlyList<TrackingAssignment>>([]); }
    }
    private sealed class Results : IIndividualResultsSource
    {
        public Task<IReadOnlyDictionary<Guid, IndividualResult>> ReadAsync(IReadOnlyList<Guid> ids, CancellationToken token) =>
            Task.FromResult<IReadOnlyDictionary<Guid, IndividualResult>>(new Dictionary<Guid, IndividualResult>());
    }
    private sealed class References : ICoordinationReferenceService
    {
        public string Protect(Guid actor, string owner) => "token-" + owner;
        public string? Unprotect(Guid actor, string token) => token.StartsWith("token-", StringComparison.Ordinal) ? token[6..] : null;
    }
}
