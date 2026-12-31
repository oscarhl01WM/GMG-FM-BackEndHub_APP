using Hub.Business.Authorization;
using Hub.Business.Identity;
using Hub.Business.RouteAssignments;
using Hub.Business.Students;
using Hub.Models.Enums;
using Hub.Models.Identity;
using Xunit;

namespace Hub.UnitTests.RouteAssignments;

public sealed class AssignmentBusinessContextSourceTests
{
    [Fact]
    public async Task ResolvesOnlyAnActiveCachedOwnerWithUniqueMatchingLocalEmail()
    {
        var fixture = new Fixture();
        var owner = fixture.Add(UserRole.Coordination, "owner@example.invalid");
        fixture.Profile = Profile("OWNER@example.invalid", true);
        var first = await fixture.Source().FindCurrentAsync(fixture.Actor.Id, fixture.StudentId, default);
        var second = await fixture.Source().FindCurrentAsync(fixture.Actor.Id, fixture.StudentId, default);
        Assert.NotNull(first);
        Assert.Equal(BusinessLifecycleState.Active, first.State);
        Assert.Equal(owner.Id, first.OwnerAccountId);
        Assert.Equal("OWNER@example.invalid", first.VerifiedOwnerEmail);
        Assert.Equal(first.Revision, second!.Revision);
        fixture.Profile = Profile("OWNER@example.invalid", false);
        var inactive = await fixture.Source().FindCurrentAsync(fixture.Actor.Id, fixture.StudentId, default);
        Assert.Null(inactive!.OwnerAccountId);
        Assert.Null(inactive.VerifiedOwnerEmail);
        Assert.NotEqual(first.Revision, inactive.Revision);
    }

    [Fact]
    public async Task AmbiguousOrUnknownOwnerDoesNotGrantPortfolioIdentity()
    {
        var fixture = new Fixture();
        fixture.Add(UserRole.Coordination, "same@example.invalid");
        fixture.Add(UserRole.Coordination, "SAME@example.invalid", UserAccountStatus.Deactivated);
        fixture.Profile = Profile("same@example.invalid", true);
        Assert.Null((await fixture.Source().FindCurrentAsync(fixture.Actor.Id, fixture.StudentId, default))!.OwnerAccountId);
        fixture.Profile = Profile("same@example.invalid", null);
        Assert.Null((await fixture.Source().FindCurrentAsync(fixture.Actor.Id, fixture.StudentId, default))!.OwnerAccountId);
    }

    [Fact]
    public async Task OwnerLookupFailurePreservesIndependentAuthorizationButNeverInventsOwner()
    {
        var fixture = new Fixture { FailProfile = true };
        var business = await fixture.Source().FindCurrentAsync(fixture.Actor.Id, fixture.StudentId, default);
        Assert.NotNull(business);
        Assert.Equal(BusinessLifecycleState.Active, business.State);
        Assert.Null(business.OwnerAccountId);
        Assert.True(business.OwnerLookupUnavailable);
        var decision = await fixture.Authorization.EvaluateForTransactionAsync(new BusinessAuthorizationContext(
            fixture.Actor.Id, ProtectedBusinessAction.Mutate, fixture.StudentId, business.State, business.OwnerAccountId, null), default);
        Assert.True(decision.Allowed);
    }

    [Fact]
    public async Task OwnerLookupFailureDoesNotAuthorizeAnOrdinaryCoordinator()
    {
        var fixture = new Fixture { FailProfile = true };
        var coordinator = fixture.Add(UserRole.Coordination, "coordinator@example.invalid");
        var business = await fixture.Source().FindCurrentAsync(coordinator.Id, fixture.StudentId, default);
        Assert.NotNull(business);
        Assert.True(business.OwnerLookupUnavailable);
        var decision = await fixture.Authorization.EvaluateForTransactionAsync(new BusinessAuthorizationContext(
            coordinator.Id, ProtectedBusinessAction.Mutate, fixture.StudentId, business.State, business.OwnerAccountId, null), default);
        Assert.False(decision.Allowed);
        Assert.Equal(AuthorizationReasonCode.OwnerNotResolved, decision.ReasonCode);
    }

    [Fact]
    public async Task UnknownCrmStateDoesNotAuthorizeEvenASuperAdmin()
    {
        var fixture = new Fixture { State = null };
        var business = await fixture.Source().FindCurrentAsync(fixture.Actor.Id, fixture.StudentId, default);
        Assert.NotNull(business);
        Assert.True(business.IsolatedStateDataFailure);
        var decision = await fixture.Authorization.EvaluateForTransactionAsync(new BusinessAuthorizationContext(
            fixture.Actor.Id, ProtectedBusinessAction.Mutate, fixture.StudentId, business.State, business.OwnerAccountId, null), default);
        Assert.False(decision.Allowed);
        Assert.Equal(AuthorizationReasonCode.BusinessStateUnavailable, decision.ReasonCode);
    }

    [Fact]
    public async Task MissingCachedOwnerReportsOwnerLookupUnavailable()
    {
        var fixture = new Fixture { MissingProfile = true };
        var business = await fixture.Source().FindCurrentAsync(fixture.Actor.Id, fixture.StudentId, default);
        Assert.NotNull(business);
        Assert.Null(business.OwnerAccountId);
        Assert.True(business.OwnerLookupUnavailable);
    }

    [Fact]
    public async Task ChangedCachedStateProducesANewRevision()
    {
        var fixture = new Fixture();
        var active = await fixture.Source().FindCurrentAsync(fixture.Actor.Id, fixture.StudentId, default);
        fixture.State = "Excluido";
        var excluded = await fixture.Source().FindCurrentAsync(fixture.Actor.Id, fixture.StudentId, default);
        Assert.Equal(BusinessLifecycleState.Excluded, excluded!.State);
        Assert.NotEqual(active!.Revision, excluded.Revision);
        Assert.Equal(2, fixture.Cache.Store.ProfileReadCalls);
    }

    [Fact]
    public async Task MissingStateIsUnknownAndHistoricalStateNeverRequiresOwnerLookup()
    {
        var fixture = new Fixture { State = null };
        Assert.Equal(BusinessLifecycleState.Unknown,
            (await fixture.Source().FindCurrentAsync(fixture.Actor.Id, fixture.StudentId, default))!.State);
        fixture.State = "Egresado";
        var historical = await fixture.Source().FindCurrentAsync(fixture.Actor.Id, fixture.StudentId, default);
        Assert.Equal(BusinessLifecycleState.Graduated, historical!.State);
        Assert.Null(historical.OwnerAccountId);
        Assert.Equal(0, fixture.OwnerLookups);
    }

    [Fact]
    public async Task DeniedActorNeverReadsCache()
    {
        var fixture = new Fixture();
        Assert.Null(await fixture.Source().FindCurrentAsync(Guid.NewGuid(), fixture.StudentId, default));
        Assert.Equal(0, fixture.Cache.Store.ProfileReadCalls);
        Assert.Single(fixture.Events);
    }

    [Fact]
    public async Task ResolvesOnlyTheRequestedCurrentBusinessAndNeverReadsUnknownOneFromCache()
    {
        var fixture = new Fixture();
        Assert.NotNull(await fixture.Source().FindCurrentAsync(fixture.Actor.Id, fixture.StudentId, default));
        Assert.Equal(1, fixture.Cache.Store.ProfileReadCalls);
        Assert.Null(await fixture.Source().FindCurrentAsync(fixture.Actor.Id, Guid.NewGuid(), default));
        Assert.Equal(1, fixture.Cache.Store.ProfileReadCalls);
    }

    [Fact]
    public async Task MissingCachedBusinessIsUnavailableAndSchedulesRefresh()
    {
        var fixture = new Fixture();
        fixture.Cache.Store.Profiles.Clear();
        Assert.Null(await fixture.Source().FindCurrentAsync(fixture.Actor.Id, fixture.StudentId, default));
        Assert.Contains(fixture.Cache.Store.Enqueued, item => item.Kind == "student" && item.Key == fixture.StudentId.ToString("D"));
    }

    [Fact]
    public async Task RetirementDoesNotInvokeExecutorWhenCachedBusinessIsMissing()
    {
        var fixture = new Fixture();
        fixture.Cache.Store.Profiles.Clear();
        var retirement = new RetirementFixture(fixture.StudentId);
        var gateway = new ActivityAssignmentRetirementGateway(retirement, [fixture.Source()], [retirement]);
        var result = await gateway.RetireAsync(new(fixture.Actor.Id, Guid.NewGuid(), "operation", null), default);
        Assert.Equal("authorization_unavailable", result.Code);
        Assert.Null(retirement.Business);
        Assert.Contains(fixture.Cache.Store.Enqueued, item => item.Kind == "student" && item.Key == fixture.StudentId.ToString("D"));
    }

    [Fact]
    public async Task RetirementPassesCachedStateAndOutageAgeToExecutor()
    {
        var fixture = new Fixture();
        var cached = fixture.Cache.Store.Profiles[fixture.StudentId];
        cached.DealFetchedAtUtc = DateTimeOffset.UtcNow.AddHours(-25);
        cached.DealLastFailureAtUtc = DateTimeOffset.UtcNow.AddMinutes(-1);
        cached.DealFailureCategory = "unavailable";
        var retirement = new RetirementFixture(fixture.StudentId);
        var gateway = new ActivityAssignmentRetirementGateway(retirement, [fixture.Source()], [retirement]);
        var result = await gateway.RetireAsync(new(fixture.Actor.Id, Guid.NewGuid(), "operation", null), default);
        Assert.Equal("retired", result.Code);
        Assert.Equal(BusinessLifecycleState.Active, retirement.Business?.State);
        Assert.Equal(cached.DealFetchedAtUtc, retirement.Business?.OldestAffectedAtUtc);
    }

    [Fact]
    public async Task PreviousContactProjectionCannotAuthorizeTheCurrentAssociation()
    {
        var fixture = new Fixture();
        fixture.Cache.Add(new StudentReference(fixture.StudentId, "deal", "previous-contact"));
        Assert.Null(await fixture.Source().FindCurrentAsync(fixture.Actor.Id, fixture.StudentId, default));
    }

    [Fact]
    public async Task OldCachedOwnerCarriesWarningAndRemainsSubjectToAuthorization()
    {
        var fixture = new Fixture();
        var owner = fixture.Add(UserRole.Coordination, "owner@example.invalid");
        fixture.Profile = Profile("owner@example.invalid", true);
        var previous = await fixture.Source().FindCurrentAsync(fixture.Actor.Id, fixture.StudentId, default);
        var cachedOwner = fixture.Cache.Store.Owners["synthetic-owner"];
        cachedOwner.FetchedAtUtc = DateTimeOffset.UtcNow.AddHours(-25);
        cachedOwner.LastFailureAtUtc = DateTimeOffset.UtcNow.AddMinutes(-1);
        cachedOwner.FailureCategory = "unavailable";
        var result = await fixture.Source().FindCurrentAsync(fixture.Actor.Id, fixture.StudentId, default);
        Assert.Equal(owner.Id, result!.OwnerAccountId);
        Assert.Equal(cachedOwner.FetchedAtUtc, result.OldestAffectedAtUtc);
        Assert.NotEqual(previous!.Revision, result.Revision);
    }

    private static StudentProfile Profile(string? email, bool? active) =>
        new(null, null, null, null, null, null, email, active, CoordinatorId: "synthetic-owner");

    private sealed class RetirementFixture(Guid studentId) : IActivityRetirementAssignmentLookup, IActivityRetirementExecutor
    {
        public AssignmentBusinessContext? Business { get; private set; }
        public Task<Guid?> FindStudentIdAsync(Guid actorId, Guid assignmentId, CancellationToken token) =>
            Task.FromResult<Guid?>(studentId);
        public Task<ActivityRetirementResult> ExecuteAsync(ActivityRetirementRequest request,
            AssignmentBusinessContext business, CancellationToken token)
        {
            Business = business;
            return Task.FromResult(new ActivityRetirementResult("retired"));
        }
    }

    private sealed class Fixture : IStudentDirectoryRepository, IAssignmentOwnerLookup,
        IUserAccountRepository, ICoverageAuthorizationReader, ISecurityEventSink, IClock
    {
        private readonly List<UserAccount> accounts = [];
        public Guid StudentId { get; } = Guid.NewGuid();
        public UserAccount Actor { get; }
        public AssignmentCacheFixture Cache { get; } = new();
        public string? State { get => Cache.Store.Profiles[StudentId].State; set => Cache.Store.Profiles[StudentId].State = value; }
        private StudentProfile profile = AssignmentBusinessContextSourceTests.Profile(null, null);
        public StudentProfile Profile
        {
            get => profile;
            set { profile = value; Cache.SetOwner("synthetic-owner", value.CoordinatorName, value.CoordinatorEmail, value.CoordinatorActive); }
        }
        public bool FailProfile { init { if (value) Cache.Store.Owners.Clear(); } }
        public bool MissingProfile { init { if (value) Cache.Store.Owners.Clear(); } }
        public int OwnerLookups { get; private set; }
        public List<SecurityEvent> Events { get; } = [];
        public DateTimeOffset UtcNow => new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
        public BusinessAuthorizationService Authorization => new(this, this, this, this);
        public Fixture()
        {
            Actor = Add(UserRole.SuperAdmin, "admin@example.invalid");
            Cache.Add(new(StudentId, "deal", "contact"), ownerId: "synthetic-owner");
            Profile = AssignmentBusinessContextSourceTests.Profile(null, null);
        }
        public AssignmentBusinessContextSource Source() => new(this, Cache.Service, this, Authorization);
        public UserAccount Add(UserRole role, string email, UserAccountStatus status = UserAccountStatus.Active)
        {
            var item = new UserAccount { Id = Guid.NewGuid(), Email = email, Role = role, Status = status,
                PasswordHash = "synthetic", CreatedAtUtc = UtcNow };
            accounts.Add(item);
            return item;
        }
        public Task<StudentReference?> FindAsync(Guid id, CancellationToken token) =>
            Task.FromResult<StudentReference?>(id == StudentId ? new(StudentId, "deal", "contact") : null);
        public Task<IReadOnlyList<StudentReference>> ListAsync(CancellationToken token) => throw new NotSupportedException();
        public Task<UserAccount?> FindByIdAsync(Guid id, CancellationToken token) => Task.FromResult(accounts.SingleOrDefault(x => x.Id == id));
        public Task<UserAccount?> FindByEmailAsync(string email, CancellationToken token) => throw new NotSupportedException();
        public Task<Guid?> FindUnambiguousCoordinationAsync(string email, CancellationToken token)
        {
            OwnerLookups++;
            var matches = accounts.Where(x => string.Equals(x.Email, email, StringComparison.OrdinalIgnoreCase)).ToArray();
            return Task.FromResult<Guid?>(matches.Length == 1 && matches[0].Role == UserRole.Coordination ? matches[0].Id : null);
        }
        Task<IReadOnlyList<UserAccount>> IUserAccountRepository.ListAsync(CancellationToken token) => Task.FromResult<IReadOnlyList<UserAccount>>(accounts);
        public Task<int> CountActiveSuperAdminsAsync(CancellationToken token) => throw new NotSupportedException();
        public Task AddAsync(UserAccount account, CancellationToken token) => throw new NotSupportedException();
        public Task UpdateAsync(UserAccount account, CancellationToken token) => throw new NotSupportedException();
        public Task<CoverageAuthorizationMatch?> FindActiveCoverageAsync(Guid delegateId, Guid ownerId, DateOnly date, CancellationToken token) =>
            Task.FromResult<CoverageAuthorizationMatch?>(null);
        public Task WriteAsync(SecurityEvent value, CancellationToken token) { Events.Add(value); return Task.CompletedTask; }
    }
}
