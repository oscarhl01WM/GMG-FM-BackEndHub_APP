using Hub.Business.Activities;
using Hub.Business.Authorization;
using Hub.Business.Identity;
using Hub.Business.RouteAssignments;
using Hub.Business.Routes;
using Hub.Business.Students;
using Hub.Models.Enums;
using Hub.Models.Identity;
using Hub.Models.Students;
using Xunit;

namespace Hub.UnitTests.RouteAssignments;

public sealed class RouteAssignmentReviewServiceTests
{
    [Fact]
    public async Task ReviewsBothBusinessesAndKeepsExcludedActivityPendingWithoutMutation()
    {
        var f = new Fixture();
        var result = await f.Service().CreateAsync(f.Request([f.Activity]), default);
        Assert.NotNull(result.PreviewId);
        Assert.Equal(2, result.Businesses.Count);
        Assert.True(result.Businesses.Single(x => x.StudentId == f.First).CanAssign);
        Assert.False(result.Businesses.Single(x => x.StudentId == f.Second).CanAssign);
        Assert.All(result.Businesses, x => Assert.Equal("excluded", Assert.Single(x.Activities).Disposition));
        Assert.Equal(2, f.Saved.Count);
        Assert.All(f.Saved, x => Assert.True(x.HasReviewedRoute));
        Assert.All(f.Saved, x => Assert.Equal(RouteUnitDisposition.Pending, Assert.Single(x.Match.Units).Disposition));
    }

    [Fact]
    public async Task HiddenConcreteBlocksEvenWhenExcluded()
    {
        var f = new Fixture { Hidden = true };
        var error = await Assert.ThrowsAsync<RoutePreviewException>(() => f.Service().CreateAsync(f.Request([f.Activity]), default));
        Assert.Equal("route_activity_hidden", error.Code);
        Assert.Empty(f.Saved);
    }

    [Fact]
    public async Task ChangedSelectionCannotCreatePreview()
    {
        var f = new Fixture();
        var error = await Assert.ThrowsAsync<RoutePreviewException>(() =>
            f.Service().CreateAsync(f.Request([]) with { SelectionRevision = Guid.NewGuid() }, default));
        Assert.Equal("selection_changed", error.Code);
        Assert.Empty(f.Saved);
    }

    [Fact]
    public async Task IneligibleBusinessIsReportedAndOtherBusinessIsReviewed()
    {
        var f = new Fixture { Ineligible = true };
        var result = await f.Service().CreateAsync(f.Request([]), default);
        Assert.Equal(f.First, Assert.Single(result.Businesses).StudentId);
        var omitted = Assert.Single(result.Omissions);
        Assert.Equal(f.Second, omitted.StudentId);
        Assert.Equal("business_ineligible", omitted.Code);
        Assert.Single(f.Saved);
    }

    [Fact]
    public async Task UnknownCrmStateIsUnavailableRatherThanIneligible()
    {
        var f = new Fixture { UnknownState = true };
        var result = await f.Service().CreateAsync(f.Request([]), default);
        var omitted = Assert.Single(result.Omissions);
        Assert.Equal(f.Second, omitted.StudentId);
        Assert.Equal("business_unavailable", omitted.Code);
        Assert.Single(f.Saved);
    }

    [Fact]
    public async Task BusinessContextChangedDuringReviewIsOmittedAndOtherBusinessContinues()
    {
        var f = new Fixture { ChangeContextOnSecondRead = true };
        var result = await f.Service().CreateAsync(f.Request([]), default);
        var omitted = Assert.Single(result.Omissions);
        Assert.Equal(f.Second, omitted.StudentId);
        Assert.Equal("business_changed", omitted.Code);
        Assert.Single(f.Saved);
        Assert.Equal(f.First, Assert.Single(result.Businesses).StudentId);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task MissingRevisionOrWrongBusinessIdentityIsOmitted(bool wrongIdentity, bool missingRevision)
    {
        var f = new Fixture { WrongIdentity = wrongIdentity, MissingRevision = missingRevision };
        var result = await f.Service().CreateAsync(f.Request([]), default);
        var omitted = Assert.Single(result.Omissions);
        Assert.Equal(f.Second, omitted.StudentId);
        Assert.Equal("business_unavailable", omitted.Code);
        Assert.Single(f.Saved);
    }

    [Fact]
    public async Task HomonymLabelsRemainStableWhenOneActivityIsExcluded()
    {
        var f = new Fixture { Homonyms = true };
        var before = await f.Service().CreateAsync(f.Request([]), default);
        var after = await f.Service().CreateAsync(f.Request([f.OtherActivity]), default);
        var first = before.Businesses.Single(x => x.StudentId == f.First).Activities;
        var second = after.Businesses.Single(x => x.StudentId == f.First).Activities;
        Assert.Equal(2, first.Select(x => x.PresentationLabel).Distinct().Count());
        Assert.All(first, activity => Assert.Equal(activity.PresentationLabel,
            second.Single(x => x.ActivityId == activity.ActivityId).PresentationLabel));
        Assert.Equal("excluded", second.Single(x => x.ActivityId == f.OtherActivity).Disposition);
    }

    [Fact]
    public async Task UsesCachedContactNamesInTheReview()
    {
        var f = new Fixture();
        f.Cache.Store.Profiles[f.First].FirstName = "Nombre";
        f.Cache.Store.Profiles[f.First].LastName = "Cacheado";
        var result = await f.Service().CreateAsync(f.Request([]), default);
        Assert.Equal("Nombre Cacheado", result.Businesses.Single(x => x.StudentId == f.First).StudentName);
    }

    [Fact]
    public async Task MissingCachedContactOmitsOnlyThatBusiness()
    {
        var f = new Fixture();
        f.Cache.Store.Profiles[f.Second].ContactState = StudentCacheComponentState.Missing;
        f.Cache.Store.Profiles[f.Second].ContactFetchedAtUtc = null;
        var result = await f.Service().CreateAsync(f.Request([]), default);
        Assert.Equal(f.First, Assert.Single(result.Businesses).StudentId);
        var omitted = Assert.Single(result.Omissions);
        Assert.Equal(f.Second, omitted.StudentId);
        Assert.Equal("business_unavailable", omitted.Code);
    }

    [Fact]
    public async Task ReviewNameDoesNotDependOnAnUnavailableOwnerProjection()
    {
        var f = new Fixture();
        f.Cache.Store.Profiles[f.First].CoordinatorId = "missing-owner";
        var result = await f.Service().CreateAsync(f.Request([]), default);
        Assert.Equal(2, result.Businesses.Count);
        Assert.Equal("Ana Prueba", result.Businesses.Single(x => x.StudentId == f.First).StudentName);
        Assert.Empty(f.Cache.Store.Enqueued);
    }

    [Fact]
    public async Task OutdatedCachedContactIsReportedInReview()
    {
        var f = new Fixture();
        var profile = f.Cache.Store.Profiles[f.First];
        profile.ContactFetchedAtUtc = DateTimeOffset.UtcNow.AddHours(-25);
        profile.ContactLastFailureAtUtc = DateTimeOffset.UtcNow.AddMinutes(-1);
        profile.ContactFailureCategory = "unavailable";
        var result = await f.Service().CreateAsync(f.Request([]), default);
        Assert.True(result.DataStatus!.HubspotOutdated);
        Assert.Equal(profile.ContactFetchedAtUtc, result.DataStatus.OldestFetchedAtUtc);
    }

    internal sealed class Fixture : IRouteSelectionStore, IRoutePreviewRepository, IRouteStore,
        IRouteAssignmentVersionSource, IRouteAssignmentCatalogSource, IExistingActivityAssignmentSource,
        IActivityCatalogRepository, IAssignmentBusinessContextSource, IStudentRouteQuery,
        IStudentDirectoryRepository, IRouteAssignmentPreviewAuthorizer,
        IUserAccountRepository, ICoverageAuthorizationReader, ISecurityEventSink, IClock
    {
        public Guid Actor { get; } = Guid.NewGuid(); public Guid Selection { get; } = Guid.NewGuid();
        public Guid Revision { get; } = Guid.NewGuid(); public Guid Version { get; } = Guid.NewGuid();
        public Guid Route { get; } = Guid.NewGuid(); public Guid Unit { get; } = Guid.NewGuid();
        public Guid Activity { get; } = Guid.NewGuid(); public Guid Type { get; } = Guid.NewGuid();
        public Guid OtherActivity { get; } = Guid.NewGuid(); public Guid OtherUnit { get; } = Guid.NewGuid();
        public Guid First { get; } = Guid.NewGuid(); public Guid Second { get; } = Guid.NewGuid();
        public bool Hidden { get; init; } public bool Ineligible { get; init; } public bool Homonyms { get; init; }
        public bool RouteInactive { get; init; }
        public bool UnknownState { get; init; } public bool ChangeContextOnSecondRead { get; init; }
        public bool WrongIdentity { get; init; } public bool MissingRevision { get; init; }
        private int secondBusinessReads;
        public AssignmentCacheFixture Cache { get; } = new();
        public List<RoutePreviewDraft> Saved { get; } = [];
        public DateTimeOffset UtcNow => new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
        public Fixture()
        {
            foreach (var id in new[] { First, Second })
            {
                var profile = Cache.Add(new(id, "deal", "contact"));
                profile.FirstName = "Ana"; profile.LastName = "Prueba";
            }
        }
        public RouteReviewRequest Request(Guid[] excluded) => new(Actor, Selection, Revision, Version, excluded);
        public RouteAssignmentReviewService Service() => new(this, this, this, this, this, this, this, [this],
            this, this, Cache.Service, this, new BusinessAuthorizationService(this, this, this, this), new RouteMatchingService(), this);
        public Task<RouteSelectionSnapshot?> FindForActorAsync(Guid actor, Guid id, CancellationToken token) =>
            Task.FromResult<RouteSelectionSnapshot?>(actor == Actor && id == Selection ? new(Selection, Actor, Revision, [First, Second], [], []) : null);
        public Task<bool> CreateAsync(RouteSelectionSnapshot value, CancellationToken token) => throw new NotSupportedException();
        public Task<bool> ReplaceAsync(RouteSelectionSnapshot value, Guid expected, CancellationToken token) => throw new NotSupportedException();
        public Task CreateAsync(Guid id, Guid actor, IReadOnlyCollection<RoutePreviewDraft> drafts, DateTimeOffset created, CancellationToken token)
        { Saved.AddRange(drafts); return Task.CompletedTask; }
        public Task CreateWithOmissionsAsync(Guid id, Guid actor, Guid version, IReadOnlyCollection<RoutePreviewDraft> drafts,
            IReadOnlyCollection<RoutePreviewOmission> omissions, DateTimeOffset created, CancellationToken token) =>
            CreateAsync(id, actor, drafts, created, token);
        public Task<StoredRoutePreview?> FindAsync(Guid id, Guid actor, CancellationToken token) => throw new NotSupportedException();
        public Task<StoredRoutePreview?> FindForUpdateAsync(Guid id, Guid actor, CancellationToken token) => throw new NotSupportedException();
        public Task<bool> InvalidateAsync(Guid id, Guid actor, CancellationToken token) => throw new NotSupportedException();
        Task<RouteVersionView?> IRouteStore.FindAsync(Guid id, CancellationToken token) => Task.FromResult<RouteVersionView?>(
            new(Route, Version, 1, "Ruta", !RouteInactive, null, Actor, UtcNow, "route-revision", Homonyms
                ? [new(Unit, Activity, "Curso", Type, !Hidden, 1, false), new(OtherUnit, OtherActivity, "Curso", Type, true, 2, false)]
                : [new(Unit, Activity, "Curso", Type, !Hidden, 1, false)], []));
        Task<RouteVersionSnapshot?> IRouteAssignmentVersionSource.FindAsync(Guid id, CancellationToken token) => Task.FromResult<RouteVersionSnapshot?>(
            new(Route, Version, 1, "Ruta", !RouteInactive, "route-revision", Homonyms
                ? [new(Unit, Activity, Type, 1, !Hidden, true, Version), new(OtherUnit, OtherActivity, Type, 2, true, true, Version)]
                : [new(Unit, Activity, Type, 1, !Hidden, true, Version)], []));
        public Task<IReadOnlyList<AssignmentCatalogActivity>> FindAsync(IReadOnlyCollection<Guid> ids, CancellationToken token) =>
            Task.FromResult<IReadOnlyList<AssignmentCatalogActivity>>(ids.Select(id =>
                new AssignmentCatalogActivity(id, Type, id != Activity || !Hidden, true, "catalog-revision")).ToArray());
        public Task<ExistingAssignmentsSnapshot> FindActiveAsync(Guid id, CancellationToken token) => Task.FromResult(new ExistingAssignmentsSnapshot(id, [], "assignments"));
        Task<ActivityDetail?> IActivityCatalogRepository.FindAsync(Guid id, CancellationToken token) => Task.FromResult<ActivityDetail?>(
            new(id, Type, "Tipo", "Curso", id != Activity || !Hidden, [], [], "catalog-revision", Actor, UtcNow, null, null));
        public Task<AssignmentBusinessContext?> FindCurrentAsync(Guid actor, Guid id, CancellationToken token)
        {
            if (id == Second) secondBusinessReads++;
            var state = id != Second ? BusinessLifecycleState.Active : UnknownState ? BusinessLifecycleState.Unknown :
                Ineligible ? BusinessLifecycleState.Graduated : BusinessLifecycleState.Active;
            var revision = id == Second && MissingRevision ? "" :
                id == Second && ChangeContextOnSecondRead && secondBusinessReads > 1 ? "changed" : "business";
            return Task.FromResult<AssignmentBusinessContext?>(new(id == Second && WrongIdentity ? Guid.NewGuid() : id, state, null, revision));
        }
        Task<StudentRouteQueryResult> IStudentRouteQuery.FindAsync(Guid actor, Guid id, CancellationToken token) => Task.FromResult(new StudentRouteQueryResult("ok"));
        Task<StudentReference?> IStudentDirectoryRepository.FindAsync(Guid id, CancellationToken token) => Task.FromResult<StudentReference?>(new(id, "deal", "contact"));
        Task<IReadOnlyList<StudentReference>> IStudentDirectoryRepository.ListAsync(CancellationToken token) => throw new NotSupportedException();
        public Task<bool> CanReviewAsync(Guid actor, AssignmentBusinessContext context, CancellationToken token) => Task.FromResult(context.StudentId == First);
        public Task<UserAccount?> FindByIdAsync(Guid id, CancellationToken token) => Task.FromResult<UserAccount?>(id == Actor
            ? new UserAccount { Id = Actor, Email = "synthetic@example.invalid", Role = UserRole.Coordination, Status = UserAccountStatus.Active, PasswordHash = "synthetic", CreatedAtUtc = UtcNow } : null);
        public Task<UserAccount?> FindByEmailAsync(string email, CancellationToken token) => throw new NotSupportedException();
        Task<IReadOnlyList<UserAccount>> IUserAccountRepository.ListAsync(CancellationToken token) => throw new NotSupportedException();
        public Task<int> CountActiveSuperAdminsAsync(CancellationToken token) => throw new NotSupportedException();
        public Task AddAsync(UserAccount account, CancellationToken token) => throw new NotSupportedException();
        public Task UpdateAsync(UserAccount account, CancellationToken token) => throw new NotSupportedException();
        public Task<CoverageAuthorizationMatch?> FindActiveCoverageAsync(Guid a, Guid b, DateOnly date, CancellationToken token) => Task.FromResult<CoverageAuthorizationMatch?>(null);
        public Task WriteAsync(SecurityEvent value, CancellationToken token) => Task.CompletedTask;
        public Task<IReadOnlyList<RouteTypeOption>> GetTypesAsync(CancellationToken token) => throw new NotSupportedException();
        public Task<IReadOnlyList<RouteActivityOption>> GetActivitiesAsync(CancellationToken token) => throw new NotSupportedException();
        public Task<IReadOnlyList<RouteVersionView>> ListAsync(bool inactive, CancellationToken token) => throw new NotSupportedException();
        public Task<RouteCopyPreview?> PreviewAsync(Guid id, CancellationToken token) => throw new NotSupportedException();
        public Task<RouteWriteResult> CreateAsync(Guid actor, RouteWriteInput input, CancellationToken token) => throw new NotSupportedException();
        public Task<RouteWriteResult> CopyAsync(Guid actor, Guid id, RouteCopyInput input, CancellationToken token) => throw new NotSupportedException();
        public Task<RouteWriteResult> SetStatusAsync(Guid id, RouteStatusInput input, CancellationToken token) => throw new NotSupportedException();
        public Task<IReadOnlyList<ActivityListItem>> ListAsync(CancellationToken token) => throw new NotSupportedException();
        public Task<ActivityConfigurationWriteResult> UpdateTemplateAsync(Guid id, byte[] version, ActivityTemplateView template, ActivityCriterion criterion, Guid actor, CancellationToken token) => throw new NotSupportedException();
        public Task<ActivityConfigurationWriteResult> UpdateAsync(Guid id, byte[] version, string properties, string criteria, Guid actor, CancellationToken token) => throw new NotSupportedException();
    }
}
