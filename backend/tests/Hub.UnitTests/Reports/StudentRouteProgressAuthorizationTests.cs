using Hub.Business.ActivityTracking;
using Hub.Business.Authorization;
using Hub.Business.Reports;
using Hub.Business.RouteAssignments;
using Hub.Business.Students;
using Hub.UnitTests.Authorization;
using Hub.Models.Enums;
using Hub.UnitTests.Students;
using Xunit;

namespace Hub.UnitTests.Reports;

public sealed class StudentRouteProgressAuthorizationTests
{
    [Fact]
    public async Task MissingActorIsRejectedBeforeDirectoryOrCache()
    {
        var accounts = new CoordinationBusinessAuthorizationTests.Fixture();
        var directory = new Directory();
        var store = new StudentCacheServiceTests.Store();
        var source = new Progress();
        var service = new StudentRouteProgressReportService(directory,
            new StudentCacheService(store, TimeProvider.System, TimeSpan.FromHours(8), 100),
            new ReportAuthorization(accounts.Service, new BusinessBatchAuthorizationService(accounts.Service)),
            source, new References(), "pipeline");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ListAsync(Guid.Empty, new(), default));
        Assert.False(directory.Called);
        Assert.Equal(0, store.ProfileReadCalls);
        Assert.False(source.Called);
    }

    [Fact]
    public async Task DeactivatedActorCannotReadTheDirectoryOrCache()
    {
        var accounts = new CoordinationBusinessAuthorizationTests.Fixture();
        var actor = accounts.AddAccount(UserRole.SuperAdmin);
        actor.Status = UserAccountStatus.Deactivated;
        var directory = new Directory();
        var store = new StudentCacheServiceTests.Store();
        var source = new Progress();
        var service = new StudentRouteProgressReportService(directory,
            new StudentCacheService(store, TimeProvider.System, TimeSpan.FromHours(8), 100),
            new ReportAuthorization(accounts.Service, new BusinessBatchAuthorizationService(accounts.Service)),
            source, new References(), "pipeline");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ListAsync(actor.Id, new(), default));
        Assert.False(directory.Called);
        Assert.Equal(0, store.ProfileReadCalls);
        Assert.False(source.Called);
    }

    private sealed class Directory : IStudentDirectoryRepository
    {
        public bool Called { get; private set; }
        public Task<IReadOnlyList<StudentReference>> ListAsync(CancellationToken token)
        { Called = true; return Task.FromResult<IReadOnlyList<StudentReference>>([]); }
        public Task<StudentReference?> FindAsync(Guid id, CancellationToken token) => throw new NotSupportedException();
    }
    private sealed class Progress : IRouteProgressSource
    {
        public bool Called { get; private set; }
        public Task<IReadOnlyDictionary<Guid, RouteProgressSummary>> ReadAsync(Guid actorId, IReadOnlyCollection<Guid> ids, CancellationToken token)
        { Called = true; return Task.FromResult<IReadOnlyDictionary<Guid, RouteProgressSummary>>(new Dictionary<Guid, RouteProgressSummary>()); }
    }
    private sealed class References : ICoordinationReferenceService
    {
        public string Protect(Guid actor, string owner) => owner;
        public string? Unprotect(Guid actor, string token) => null;
    }
}
