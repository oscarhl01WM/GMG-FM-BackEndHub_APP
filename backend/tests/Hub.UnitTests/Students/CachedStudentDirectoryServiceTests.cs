using Hub.Business.Authorization;
using Hub.Business.Students;
using Hub.Models.Enums;
using Hub.Models.Students;
using Xunit;

namespace Hub.UnitTests.Students;

public sealed class CachedStudentDirectoryServiceTests
{
    [Fact]
    public async Task TextFiltersIgnoreAccentsWithoutConflatingEnye()
    {
        var reference = new StudentReference(Guid.NewGuid(), "deal", "contact");
        var data = new StudentDirectoryServiceTests.FakeData([reference]);
        var store = new StudentCacheServiceTests.Store();
        var now = DateTimeOffset.UtcNow;
        store.Profiles[reference.Id] = new(reference.Id, 0, "contact")
        { FirstName = "María", LastName = "Muñoz", State = "Activo", Specialty = "Informática",
          ContactState = StudentCacheComponentState.Available, DealState = StudentCacheComponentState.Available,
          ContactFetchedAtUtc = now, DealFetchedAtUtc = now };
        var service = Create(data, store);
        var actor = data.ActorId(UserRole.SuperAdmin);
        var matched = await service.ListAsync(actor, UserRole.SuperAdmin, "Activo", 1,
            new Dictionary<string, string> { ["name"] = "MARIA MUÑOZ", ["specialty"] = "informatica" }, null, null, default);
        Assert.Equal(reference.Id, Assert.Single(matched.Items).Id);
        var differentLetter = await service.ListAsync(actor, UserRole.SuperAdmin, "Activo", 1,
            new Dictionary<string, string> { ["name"] = "munoz" }, null, null, default);
        Assert.Empty(differentLetter.Items);
    }

    [Fact]
    public async Task DirectoryAndProfileReadAuthorizedCacheWithoutDirectCrmReads()
    {
        var reference = new StudentReference(Guid.NewGuid(), "deal", "contact");
        var data = new StudentDirectoryServiceTests.FakeData([reference]);
        var store = new StudentCacheServiceTests.Store();
        var now = DateTimeOffset.UtcNow;
        store.Profiles[reference.Id] = new StudentCrmCacheRecord(reference.Id, 0, "contact")
        {
            FirstName = "Nombre", LastName = "Prueba", State = "Activo", Specialty = "Redes",
            Email = "synthetic@example.test", ContactState = StudentCacheComponentState.Available,
            DealState = StudentCacheComponentState.Available, ContactFetchedAtUtc = now, DealFetchedAtUtc = now
        };
        var service = Create(data, store);
        var actor = data.ActorId(UserRole.SuperAdmin);
        var page = await service.ListAsync(actor, UserRole.SuperAdmin, "Activo", 1, null, null, null, default);
        Assert.Equal("Nombre Prueba", Assert.Single(page.Items).Name);
        Assert.False(page.DataStatus!.HubspotOutdated);
        var profile = (await service.GetAsync(actor, reference.Id, default))!;
        Assert.Equal("synthetic@example.test", profile.Email);
        Assert.DoesNotContain("\"Partial\"", System.Text.Json.JsonSerializer.Serialize(profile.DataStatus));
        Assert.Equal(0, data.StateReads);
        Assert.Equal(0, data.ProfileReads);
    }

    [Fact]
    public async Task ColdDirectoryRemainsPendingAndColdProfileIsUnavailable()
    {
        var reference = new StudentReference(Guid.NewGuid(), "deal", "contact");
        var data = new StudentDirectoryServiceTests.FakeData([reference]);
        var service = Create(data, new StudentCacheServiceTests.Store());
        var actor = data.ActorId(UserRole.SuperAdmin);
        await Assert.ThrowsAsync<StudentCachePendingException>(() => service.ListAsync(actor, UserRole.SuperAdmin, "Activo", 1, null, null, null, default));
        await Assert.ThrowsAsync<StudentCacheUnavailableException>(() => service.GetAsync(actor, reference.Id, default));
    }

    [Fact]
    public async Task CoordinationDefaultAndFiltersUseCachedOwnerAndPreserveOtherOptions()
    {
        var own = new StudentReference(Guid.NewGuid(), "deal-a", "contact-a");
        var other = new StudentReference(Guid.NewGuid(), "deal-b", "contact-b");
        var data = new StudentDirectoryServiceTests.FakeData([own, other]);
        var store = new StudentCacheServiceTests.Store();
        var now = DateTimeOffset.UtcNow;
        foreach (var (reference, owner, first) in new[] { (own, "owner-a", "Propio"), (other, "owner-b", "Otro") })
            store.Profiles[reference.Id] = new(reference.Id, 0, reference.HubspotContactId)
            { FirstName = first, State = "Activo", CoordinatorId = owner, DealState = StudentCacheComponentState.Available,
              ContactState = StudentCacheComponentState.Available, DealFetchedAtUtc = now, ContactFetchedAtUtc = now };
        store.Owners["owner-a"] = new() { OwnerId = "owner-a", Name = "Coordinación A", Email = "coord@example.test", Active = true, State = StudentCacheComponentState.Available, FetchedAtUtc = now };
        store.Owners["owner-b"] = new() { OwnerId = "owner-b", Name = "Coordinación B", Email = "other@example.test", Active = true, State = StudentCacheComponentState.Available, FetchedAtUtc = now };
        var actor = data.ActorId(UserRole.Coordination);
        var lookup = new StudentCrmOwnerLookupRecord(actor);
        lookup.RecordSuccess(OwnerLookupOutcome.Found, "owner-a", now);
        store.Lookups[actor] = lookup;
        store.Targets[actor] = new(actor, "coord@example.test", 0);
        var service = Create(data, store);
        var initial = await service.ListAsync(actor, UserRole.Coordination, "Activo", 1, null, null, "coord@example.test", default);
        Assert.Equal(own.Id, Assert.Single(initial.Items).Id);
        Assert.Equal(new[] { "Coordinación A", "Coordinación B" }, initial.CoordinationOptions);
        var selected = await service.ListAsync(actor, UserRole.Coordination, "Activo", 1,
            new Dictionary<string, string> { ["name"] = "otro" }, "Coordinación B", "coord@example.test", default);
        Assert.Equal(other.Id, Assert.Single(selected.Items).Id);
        Assert.Equal(0, data.ProfileReads);
    }

    [Fact]
    public async Task UnauthorizedActorCannotCauseCacheReads()
    {
        var reference = new StudentReference(Guid.NewGuid(), "deal", "contact");
        var data = new StudentDirectoryServiceTests.FakeData([reference]);
        var store = new StudentCacheServiceTests.Store();
        var result = await Create(data, store).ListAsync(Guid.NewGuid(), UserRole.SuperAdmin, "Activo", 1, null, null, null, default);
        Assert.Empty(result.Items);
        Assert.Equal(0, store.ProfileReadCalls);
        Assert.Single(data.Events);
    }

    [Fact]
    public async Task UnusedContactInAnotherStateDoesNotCauseOutageWarning()
    {
        var visible = new StudentReference(Guid.NewGuid(), "deal-a", "contact-a");
        var outside = new StudentReference(Guid.NewGuid(), "deal-b", "contact-b");
        var data = new StudentDirectoryServiceTests.FakeData([visible, outside]);
        var store = new StudentCacheServiceTests.Store();
        var now = DateTimeOffset.UtcNow;
        store.Profiles[visible.Id] = new(visible.Id, 0, visible.HubspotContactId)
        { State = "Activo", DealState = StudentCacheComponentState.Available, ContactState = StudentCacheComponentState.Available,
          DealFetchedAtUtc = now, ContactFetchedAtUtc = now };
        store.Profiles[outside.Id] = new(outside.Id, 0, outside.HubspotContactId)
        { State = "Fuera del alcance", DealState = StudentCacheComponentState.Available, ContactState = StudentCacheComponentState.Available,
          DealFetchedAtUtc = now, ContactFetchedAtUtc = now.AddHours(-25), ContactLastFailureAtUtc = now.AddMinutes(-1), ContactFailureCategory = "unavailable" };
        var result = await Create(data, store).ListAsync(data.ActorId(UserRole.SuperAdmin), UserRole.SuperAdmin, "Activo", 1, null, null, null, default);
        Assert.Single(result.Items);
        Assert.False(result.DataStatus!.HubspotOutdated);
    }

    [Fact]
    public async Task OutOfScopeDealDoesNotWaitForUnusedContact()
    {
        var reference = new StudentReference(Guid.NewGuid(), "deal", "contact");
        var data = new StudentDirectoryServiceTests.FakeData([reference]);
        var store = new StudentCacheServiceTests.Store();
        store.Profiles[reference.Id] = new(reference.Id, 0, reference.HubspotContactId)
        { State = "Fuera del alcance", DealState = StudentCacheComponentState.Available, DealFetchedAtUtc = DateTimeOffset.UtcNow };
        var result = await Create(data, store).ListAsync(data.ActorId(UserRole.SuperAdmin), UserRole.SuperAdmin, "Activo", 1, null, null, null, default);
        Assert.Empty(result.Items);
        Assert.False(result.DataStatus!.Partial);
        Assert.Empty(store.Enqueued);
    }

    [Fact]
    public async Task CachedDirectoryAppliesFiltersBeforePagination()
    {
        var references = Enumerable.Range(0, 21).Select(i => new StudentReference(Guid.NewGuid(), $"deal-{i}", $"contact-{i}")).ToArray();
        var data = new StudentDirectoryServiceTests.FakeData(references);
        var store = new StudentCacheServiceTests.Store();
        var now = DateTimeOffset.UtcNow;
        foreach (var reference in references)
            store.Profiles[reference.Id] = new(reference.Id, 0, reference.HubspotContactId)
            { FirstName = "Coincide", State = "Activo", DealState = StudentCacheComponentState.Available,
              ContactState = StudentCacheComponentState.Available, DealFetchedAtUtc = now, ContactFetchedAtUtc = now };
        var result = await Create(data, store).ListAsync(data.ActorId(UserRole.SuperAdmin), UserRole.SuperAdmin, "Activo", 2,
            new Dictionary<string, string> { ["name"] = "coincide" }, null, null, default);
        Assert.Equal(21, result.Total);
        Assert.Equal(2, result.TotalPages);
        Assert.Single(result.Items);
    }

    [Fact]
    public async Task SessionOwnerDistinguishesPendingFromConfirmedMissing()
    {
        var data = new StudentDirectoryServiceTests.FakeData([]);
        var store = new StudentCacheServiceTests.Store();
        var service = Create(data, store);
        var actor = data.ActorId(UserRole.Coordination);
        await Assert.ThrowsAsync<StudentCachePendingException>(() => service.ListAsync(actor, UserRole.Coordination, "Activo", 1,
            null, null, "coord@example.test", default));
        var lookup = new StudentCrmOwnerLookupRecord(actor);
        lookup.RecordSuccess(OwnerLookupOutcome.NotFound, null, DateTimeOffset.UtcNow);
        store.Lookups[actor] = lookup;
        await Assert.ThrowsAsync<StudentCacheUnavailableException>(() => service.ListAsync(actor, UserRole.Coordination, "Activo", 1,
            null, null, "coord@example.test", default));
    }

    private static CachedStudentDirectoryService Create(StudentDirectoryServiceTests.FakeData data, StudentCacheServiceTests.Store store)
    {
        var authorization = new BusinessAuthorizationService(data, data, data, data);
        return new CachedStudentDirectoryService(data, new StudentCacheService(store, TimeProvider.System, TimeSpan.FromHours(8), 100),
            authorization, new BusinessBatchAuthorizationService(authorization), TimeProvider.System);
    }
}
