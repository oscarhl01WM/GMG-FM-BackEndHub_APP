using Hub.Business.Authorization;
using Hub.Business.Identity;
using Hub.Business.RouteAssignments;
using Hub.Business.Students;
using Hub.Models.Enums;
using Hub.Models.Identity;
using Xunit;

namespace Hub.UnitTests.RouteAssignments;

public sealed class RouteSelectionSourceTests
{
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
    }

    [Fact]
    public async Task RejectsUnauthorizedActorBeforeReadingDirectory()
    {
        var fake = new Fixture();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fake.Source().FindAllFilteredAsync(
            Guid.NewGuid(), new(null, null, null), default));
        Assert.Equal(0, fake.DirectoryReads);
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

    private sealed class Fixture : IStudentDirectoryRepository, IStudentStateReader, IStudentProfileReader,
        IUserAccountRepository, ICoverageAuthorizationReader, ISecurityEventSink, IClock
    {
        public UserAccount Actor { get; } = new() { Id = Guid.NewGuid(), Email = "actor@example.invalid",
            Role = UserRole.Coordination, Status = UserAccountStatus.Active, PasswordHash = "synthetic", CreatedAtUtc = DateTimeOffset.UtcNow };
        public List<StudentReference> Active { get; } = Enumerable.Range(0, 25)
            .Select(i => new StudentReference(Guid.NewGuid(), $"active-{i}", $"contact-{i}")).ToList();
        public StudentReference Historical { get; } = new(Guid.NewGuid(), "historical", "contact-old");
        public int DirectoryReads { get; private set; }
        public bool DuplicateNames { get; init; }
        public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
        public RouteSelectionSource Source() => new(this, this, this, new BusinessAuthorizationService(this, this, this, this));
        public Task<IReadOnlyList<StudentReference>> ListAsync(CancellationToken token)
        { DirectoryReads++; return Task.FromResult<IReadOnlyList<StudentReference>>([.. Active, Historical]); }
        public Task<StudentReference?> FindAsync(Guid id, CancellationToken token) =>
            Task.FromResult(Active.Append(Historical).SingleOrDefault(x => x.Id == id));
        public Task<string?> ReadStateAsync(string id, CancellationToken token) => Task.FromResult<string?>(id == "historical" ? "Egresado" : "Activo");
        public Task<StudentProfile> ReadAsync(string deal, string contact, CancellationToken token)
        {
            if (deal == "historical") throw new InvalidOperationException("No debe consultarse el perfil histórico.");
            return Task.FromResult(new StudentProfile("Ana", "Prueba", null, "ana@ejemplo.invalid", null, "Contabilidad", null, true, "Zona Norte",
                DuplicateNames && deal == "active-0" ? "owner-other" : "owner-north"));
        }
        public Task<StudentProfile> ReadDirectoryAsync(string deal, string contact, CancellationToken token) => ReadAsync(deal, contact, token);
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
