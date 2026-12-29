using Hub.Business.Authorization;
using Hub.Business.Students;
using Hub.Models.Enums;
using Hub.Models.Students;
using Xunit;

namespace Hub.UnitTests.Students;

public sealed class StudentDirectProfileReadTests
{
    [Fact]
    public async Task SuperAdminReceivesFreshDataAfterSuccessfulDirectRead()
    {
        var reference = new StudentReference(Guid.NewGuid(), "deal", "contact");
        var data = new StudentDirectoryServiceTests.FakeData([reference]);
        var store = new StudentCacheRefreshEngineTests.Store { Lease = new(Guid.NewGuid(), 1, DateTimeOffset.UtcNow.AddMinutes(1)) };
        var service = Create(data, store, new StudentCacheRefreshEngineTests.Source());
        var result = await service.ReadAsync(data.ActorId(UserRole.SuperAdmin), reference.Id, default);
        Assert.Equal("Nombre", result!.Name);
        Assert.Equal(1, store.LeaseAcquisitions);
    }

    [Fact]
    public async Task AssociationChangeDuringDirectReadRejectsResponse()
    {
        var reference = new StudentReference(Guid.NewGuid(), "deal", "contact");
        var references = new[] { reference };
        var data = new StudentDirectoryServiceTests.FakeData(references);
        var store = new StudentCacheRefreshEngineTests.Store { Lease = new(Guid.NewGuid(), 1, DateTimeOffset.UtcNow.AddMinutes(1)) };
        var source = new StudentCacheRefreshEngineTests.Source { OnContactsRead = () => references[0] = reference with { HubspotContactId = "new", AssociationGeneration = 1 } };
        var service = Create(data, store, source);
        await Assert.ThrowsAsync<StudentCacheUnavailableException>(() => service.ReadAsync(data.ActorId(UserRole.SuperAdmin), reference.Id, default));
    }
    [Fact]
    public async Task CoordinationCannotRequestDirectReads()
    {
        var reference = new StudentReference(Guid.NewGuid(), "deal", "contact");
        var data = new StudentDirectoryServiceTests.FakeData([reference]);
        var store = new StudentCacheRefreshEngineTests.Store();
        var service = Create(data, store, new StudentCacheRefreshEngineTests.Source());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ReadAsync(data.ActorId(UserRole.Coordination), reference.Id, default));
        Assert.Equal(0, store.LeaseAcquisitions);
    }

    [Fact]
    public async Task HubSpotFailureDoesNotFallBackToExistingCache()
    {
        var reference = new StudentReference(Guid.NewGuid(), "deal", "contact");
        var data = new StudentDirectoryServiceTests.FakeData([reference]);
        var store = new StudentCacheRefreshEngineTests.Store { Lease = new(Guid.NewGuid(), 1, DateTimeOffset.UtcNow.AddMinutes(1)) };
        store.Profiles[reference.Id] = new StudentCrmCacheRecord(reference.Id, 0, "contact")
        { FirstName = "Dato anterior", DealState = StudentCacheComponentState.Available, ContactState = StudentCacheComponentState.Available,
          DealFetchedAtUtc = DateTimeOffset.UtcNow, ContactFetchedAtUtc = DateTimeOffset.UtcNow };
        var service = Create(data, store, new StudentCacheRefreshEngineTests.Source { FailContacts = true });
        await Assert.ThrowsAsync<StudentCacheUnavailableException>(() => service.ReadAsync(data.ActorId(UserRole.SuperAdmin), reference.Id, default));
    }

    private static StudentDirectProfileReadService Create(StudentDirectoryServiceTests.FakeData data,
        StudentCacheRefreshEngineTests.Store store, StudentCacheRefreshEngineTests.Source source)
    {
        var authorization = new BusinessAuthorizationService(data, data, data, data);
        var cache = new StudentCacheService(store, TimeProvider.System, TimeSpan.FromHours(8), 50);
        var directory = new CachedStudentDirectoryService(data, cache, authorization, new BusinessBatchAuthorizationService(authorization), TimeProvider.System);
        var engine = new StudentCacheRefreshEngine(store, source, source, TimeProvider.System, "pipeline");
        return new StudentDirectProfileReadService(data, data, store, engine, directory,
            new StudentCrmRateLimiter(TimeProvider.System, TimeSpan.FromMilliseconds(1)), TimeSpan.FromMinutes(2), TimeSpan.FromSeconds(30));
    }
}
