using Hub.Business.Authorization;
using Hub.Business.Identity;
using Hub.Business.RouteAssignments;
using Hub.Business.Students;
using Hub.Models.Enums;
using Hub.Models.Identity;
using Hub.Models.Students;
using Xunit;

namespace Hub.UnitTests.RouteAssignments;

public sealed class RouteSelectionSourceTests
{
    [Fact]
    public async Task SearchMatchesNamesWithoutAccentsAndPreservesEnye()
    {
        var fake = new Fixture();
        var source = fake.Source();
        var profile = fake.Cache.Store.Profiles[fake.Active[0].Id];
        profile.FirstName = "María";
        profile.LastName = "Muñoz";
        var match = await source.FindAllFilteredAsync(fake.Actor.Id, new("MARIA MUÑOZ", null, null), default);
        Assert.Equal(fake.Active[0].Id, Assert.Single(match));
        var page = await source.FindPageAsync(fake.Actor.Id, new("maria muñoz", null, null), 1, default);
        Assert.Equal(fake.Active[0].Id, Assert.Single(page.Items).StudentId);
        Assert.Equal(1, page.Total);
        Assert.Empty(await source.FindAllFilteredAsync(fake.Actor.Id, new("MUNOZ", null, null), default));
    }

    [Fact]
    public async Task ResolvesEveryActiveMatchWithCombinedRealDirectoryValues()
    {
        var fake = new Fixture();
        var result = await fake.Source().FindAllFilteredAsync(fake.Actor.Id,
            new("ejemplo.invalid", "Contabilidad", "owner-north"), default);
        Assert.Equal(25, result.Count);
        Assert.All(result, id => Assert.Contains(fake.Active, reference => reference.Id == id));
        Assert.Equal(25, result.Distinct().Count());
        var page = await fake.Source().FindPageAsync(fake.Actor.Id, new(null, "Contabilidad", "owner-north"), 2, default);
        Assert.Equal(5, page.Items.Count);
        Assert.Equal(25, page.Total);
        Assert.Equal(2, page.TotalPages);
        Assert.Equal(2, fake.Cache.Store.ProfileReadCalls);
    }

    [Fact]
    public async Task RejectsUnauthorizedActorBeforeReadingDirectory()
    {
        var fake = new Fixture();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fake.Source().FindAllFilteredAsync(
            Guid.NewGuid(), new(null, null, null), default));
        Assert.Equal(0, fake.DirectoryReads);
        Assert.Equal(0, fake.Cache.Store.ProfileReadCalls);
    }

    [Fact]
    public async Task ManualSelectionIncludesOnlyActiveBusinessesInConfiguredPipeline()
    {
        var fake = new Fixture();
        var requested = new[] { fake.Active[0].Id, fake.Historical.Id, Guid.NewGuid() };
        var result = await fake.Source().FindEligibleAsync(fake.Actor.Id, requested, default);
        Assert.Equal(fake.Active[0].Id, Assert.Single(result));
    }

    [Fact]
    public async Task CoordinatorsWithTheSameNameRemainDistinctByHubSpotIdentity()
    {
        var fake = new Fixture { DuplicateNames = true };
        var source = fake.Source();
        var page = await source.FindPageAsync(fake.Actor.Id, new(null, null, null), 1, default);
        Assert.Equal(2, page.Coordinations.Count);
        Assert.NotEqual(page.Coordinations[0].Name, page.Coordinations[1].Name);
        Assert.Equal("owner-other", page.Coordinations.Single(x => x.Value == "owner-other").Value);
        var filtered = await source.FindAllFilteredAsync(fake.Actor.Id, new(null, null, "owner-other"), default);
        Assert.Single(filtered);
    }

    [Fact]
    public async Task MissingCacheDoesNotPresentAnIncompleteSelectionAndSchedulesRefresh()
    {
        var fake = new Fixture();
        var source = fake.Source();
        fake.Cache.Store.Profiles.Remove(fake.Active[0].Id);
        await Assert.ThrowsAsync<StudentCacheUnavailableException>(() => source.FindPageAsync(fake.Actor.Id, new(null, null, null), 1, default));
        Assert.Contains(fake.Cache.Store.Enqueued, item => item.Kind == "student" && item.Key == fake.Active[0].Id.ToString("D"));
    }

    [Fact]
    public async Task CachedProfileForPreviousContactCannotBeSelected()
    {
        var fake = new Fixture();
        var source = fake.Source();
        var reference = fake.Active[0];
        fake.Cache.Add(reference with { HubspotContactId = "previous-contact" });
        await Assert.ThrowsAsync<StudentCacheUnavailableException>(() => source.FindEligibleAsync(fake.Actor.Id, [reference.Id], default));
    }

    [Fact]
    public async Task ExcludedPipelineIsNeverSelectable()
    {
        var fake = new Fixture();
        var source = fake.Source();
        fake.Cache.Store.Profiles[fake.Active[0].Id].DealState = StudentCacheComponentState.Excluded;
        var result = await source.FindEligibleAsync(fake.Actor.Id, [fake.Active[0].Id], default);
        Assert.Empty(result);
    }

    [Fact]
    public async Task HistoricalBusinessWithoutContactOrOwnerDoesNotBlockActiveSelection()
    {
        var fake = new Fixture();
        var source = fake.Source();
        var historical = fake.Cache.Store.Profiles[fake.Historical.Id];
        historical.ContactState = StudentCacheComponentState.Missing;
        historical.ContactFetchedAtUtc = null;
        historical.CoordinatorId = "missing-owner";
        var page = await source.FindPageAsync(fake.Actor.Id, new(null, null, null), 1, default);
        Assert.Equal(25, page.Total);
        Assert.Empty(fake.Cache.Store.Enqueued);
    }

    [Fact]
    public async Task OldCachedFailureIsReportedOnSelectionPage()
    {
        var fake = new Fixture();
        var source = fake.Source();
        var profile = fake.Cache.Store.Profiles[fake.Active[0].Id];
        profile.DealFetchedAtUtc = DateTimeOffset.UtcNow.AddHours(-25);
        profile.DealLastFailureAtUtc = DateTimeOffset.UtcNow.AddMinutes(-1);
        profile.DealFailureCategory = "unavailable";
        var page = await source.FindPageAsync(fake.Actor.Id, new(null, null, null), 1, default);
        Assert.True(page.DataStatus!.HubspotOutdated);
        Assert.Equal(profile.DealFetchedAtUtc, page.DataStatus.OldestFetchedAtUtc);
    }

    private sealed class Fixture : IStudentDirectoryRepository,
        IUserAccountRepository, ICoverageAuthorizationReader, ISecurityEventSink, IClock
    {
        public UserAccount Actor { get; } = new() { Id = Guid.NewGuid(), Email = "actor@example.invalid",
            Role = UserRole.Coordination, Status = UserAccountStatus.Active, PasswordHash = "synthetic", CreatedAtUtc = DateTimeOffset.UtcNow };
        public List<StudentReference> Active { get; } = Enumerable.Range(0, 25)
            .Select(i => new StudentReference(Guid.NewGuid(), $"active-{i}", $"contact-{i}")).ToList();
        public StudentReference Historical { get; } = new(Guid.NewGuid(), "historical", "contact-old");
        public int DirectoryReads { get; private set; }
        public bool DuplicateNames { get; init; }
        public AssignmentCacheFixture Cache { get; } = new();
        private bool initialized;
        public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
        public RouteSelectionSource Source()
        {
            if (!initialized)
            {
                foreach (var reference in Active.Append(Historical))
                {
                    var owner = DuplicateNames && reference == Active[0] ? "owner-other" : "owner-north";
                    var profile = Cache.Add(reference, reference == Historical ? "Egresado" : "Activo", owner);
                    profile.FirstName = "Ana"; profile.LastName = "Prueba"; profile.Email = "ana@ejemplo.invalid";
                    profile.TechnicalSpecialty = "Contabilidad";
                }
                Cache.SetOwner("owner-north", "Zona Norte", null, true);
                Cache.SetOwner("owner-other", "Zona Norte", null, true);
                initialized = true;
            }
            return new(this, Cache.Service, new BusinessAuthorizationService(this, this, this, this));
        }
        public Task<IReadOnlyList<StudentReference>> ListAsync(CancellationToken token)
        { DirectoryReads++; return Task.FromResult<IReadOnlyList<StudentReference>>([.. Active, Historical]); }
        public Task<StudentReference?> FindAsync(Guid id, CancellationToken token) =>
            Task.FromResult(Active.Append(Historical).SingleOrDefault(x => x.Id == id));
        public Task<UserAccount?> FindByIdAsync(Guid id, CancellationToken token) => Task.FromResult(id == Actor.Id ? Actor : null);
        public Task<UserAccount?> FindByEmailAsync(string email, CancellationToken token) => throw new NotSupportedException();
        Task<IReadOnlyList<UserAccount>> IUserAccountRepository.ListAsync(CancellationToken token) => throw new NotSupportedException();
        public Task<int> CountActiveSuperAdminsAsync(CancellationToken token) => throw new NotSupportedException();
        public Task AddAsync(UserAccount account, CancellationToken token) => throw new NotSupportedException();
        public Task UpdateAsync(UserAccount account, CancellationToken token) => throw new NotSupportedException();
        public Task<CoverageAuthorizationMatch?> FindActiveCoverageAsync(Guid a, Guid b, DateOnly date, CancellationToken token) =>
            Task.FromResult<CoverageAuthorizationMatch?>(null);
        public Task WriteAsync(SecurityEvent value, CancellationToken token) => Task.CompletedTask;
    }
}
