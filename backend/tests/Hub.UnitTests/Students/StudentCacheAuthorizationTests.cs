using Hub.Business.Authorization;
using Hub.Business.Students;
using Hub.Models.Enums;
using Hub.Models.Students;
using Xunit;

namespace Hub.UnitTests.Students;

public sealed class StudentCacheAuthorizationTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(null, false)]
    public async Task PortfolioRequiresConfirmedActiveOwner(bool? ownerActive, bool allowed)
    {
        var student = new StudentReference(Guid.NewGuid(), "deal", "contact");
        var data = new StudentDirectoryServiceTests.FakeData([student]);
        var store = StoreWith(student, ownerActive, "Activo");
        var actor = data.ActorId(UserRole.Coordination);
        var resolver = Create(data, store, new OwnerResolver(actor));
        var result = await resolver.AuthorizeMutationAsync(actor, student.Id, default);
        Assert.Equal(allowed, result.Decision.Allowed);
    }

    [Fact]
    public async Task UnknownBusinessStateAndDisabledAccountDoNotAuthorize()
    {
        var student = new StudentReference(Guid.NewGuid(), "deal", "contact");
        var data = new StudentDirectoryServiceTests.FakeData([student]);
        var store = StoreWith(student, true, null);
        var resolver = Create(data, store, new OwnerResolver(data.ActorId(UserRole.SuperAdmin)));
        Assert.False((await resolver.AuthorizeMutationAsync(data.ActorId(UserRole.SuperAdmin), student.Id, default)).Decision.Allowed);
        store.Profiles[student.Id].State = "Activo";
        data.ActorStatus = UserAccountStatus.Deactivated;
        Assert.False((await resolver.AuthorizeMutationAsync(data.ActorId(UserRole.SuperAdmin), student.Id, default)).Decision.Allowed);
    }

    [Fact]
    public async Task OldCoordinatorRemainsUsableDuringFailureAndSignalsItsAge()
    {
        var student = new StudentReference(Guid.NewGuid(), "deal", "contact");
        var data = new StudentDirectoryServiceTests.FakeData([student]);
        var store = StoreWith(student, true, "Activo");
        store.Owners["owner"].FetchedAtUtc = DateTimeOffset.UtcNow.AddHours(-25);
        store.Owners["owner"].LastFailureAtUtc = DateTimeOffset.UtcNow.AddMinutes(-1);
        store.Owners["owner"].FailureCategory = "unavailable";
        var actor = data.ActorId(UserRole.Coordination);
        var result = await Create(data, store, new OwnerResolver(actor)).AuthorizeMutationAsync(actor, student.Id, default);
        Assert.True(result.Decision.Allowed);
        Assert.True(result.DataStatus.HubspotOutdated);
        Assert.NotNull(result.DataStatus.OldestFetchedAtUtc);
    }

    [Fact]
    public async Task AmbiguousLocalOwnerDoesNotGrantOwnPortfolio()
    {
        var student = new StudentReference(Guid.NewGuid(), "deal", "contact");
        var data = new StudentDirectoryServiceTests.FakeData([student]);
        var store = StoreWith(student, true, "Activo");
        var actor = data.ActorId(UserRole.Coordination);
        var result = await Create(data, store, new NoOwner()).AuthorizeMutationAsync(actor, student.Id, default);
        Assert.False(result.Decision.Allowed);
    }

    [Fact]
    public async Task UnusedOldContactDoesNotMarkAuthorizationAsOutdated()
    {
        var student = new StudentReference(Guid.NewGuid(), "deal", "contact");
        var data = new StudentDirectoryServiceTests.FakeData([student]);
        var store = StoreWith(student, true, "Activo");
        store.Profiles[student.Id].ContactFetchedAtUtc = DateTimeOffset.UtcNow.AddHours(-25);
        store.Profiles[student.Id].ContactLastFailureAtUtc = DateTimeOffset.UtcNow.AddMinutes(-1);
        store.Profiles[student.Id].ContactFailureCategory = "unavailable";
        var actor = data.ActorId(UserRole.Coordination);
        var result = await Create(data, store, new OwnerResolver(actor)).AuthorizeMutationAsync(actor, student.Id, default);
        Assert.True(result.Decision.Allowed);
        Assert.False(result.DataStatus.HubspotOutdated);
    }

    [Fact]
    public async Task MissingContactDoesNotOverrideAvailableStateAndOwnerForAuthorization()
    {
        var student = new StudentReference(Guid.NewGuid(), "deal", "contact");
        var data = new StudentDirectoryServiceTests.FakeData([student]);
        var store = StoreWith(student, true, "Activo");
        store.Profiles[student.Id].ContactFetchedAtUtc = null;
        store.Profiles[student.Id].ContactState = StudentCacheComponentState.Error;
        var actor = data.ActorId(UserRole.Coordination);
        var result = await Create(data, store, new OwnerResolver(actor)).AuthorizeMutationAsync(actor, student.Id, default);
        Assert.True(result.Decision.Allowed);
    }

    [Fact]
    public async Task MissingOwnerKeepsStateAvailableAndDelegatesToExistingRoleRules()
    {
        var student = new StudentReference(Guid.NewGuid(), "deal", "contact");
        var data = new StudentDirectoryServiceTests.FakeData([student]);
        var store = StoreWith(student, true, "Activo");
        store.Owners.Clear();
        var resolver = Create(data, store, new NoOwner());
        var admin = await resolver.AuthorizeMutationAsync(data.ActorId(UserRole.SuperAdmin), student.Id, default);
        var coordinator = await resolver.AuthorizeMutationAsync(data.ActorId(UserRole.Coordination), student.Id, default);
        Assert.True(admin.Decision.Allowed);
        Assert.False(coordinator.Decision.Allowed);
    }

    private static StudentCacheServiceTests.Store StoreWith(StudentReference student, bool? active, string? state)
    {
        var now = DateTimeOffset.UtcNow;
        var store = new StudentCacheServiceTests.Store();
        store.Profiles[student.Id] = new(student.Id, 0, student.HubspotContactId)
        { State = state, CoordinatorId = "owner", DealState = StudentCacheComponentState.Available,
          ContactState = StudentCacheComponentState.Available, DealFetchedAtUtc = now, ContactFetchedAtUtc = now };
        store.Owners["owner"] = new StudentCrmOwnerCacheRecord
        { OwnerId = "owner", Email = "coord@example.test", Active = active, State = StudentCacheComponentState.Available, FetchedAtUtc = now };
        return store;
    }

    private static StudentBusinessAuthorizationContextResolver Create(StudentDirectoryServiceTests.FakeData data,
        StudentCacheServiceTests.Store store, IStudentOwnerAccountResolver owners)
    {
        var auth = new BusinessAuthorizationService(data, data, data, data);
        return new StudentBusinessAuthorizationContextResolver(data, new StudentCacheService(store, TimeProvider.System, TimeSpan.FromHours(8), 100), owners, auth, TimeProvider.System);
    }

    private sealed class OwnerResolver(Guid id) : IStudentOwnerAccountResolver
    {
        public Task<Guid?> FindActiveUniqueByEmailAsync(string email, CancellationToken ct) => Task.FromResult<Guid?>(id);
    }
    private sealed class NoOwner : IStudentOwnerAccountResolver
    {
        public Task<Guid?> FindActiveUniqueByEmailAsync(string email, CancellationToken ct) => Task.FromResult<Guid?>(null);
    }
}
