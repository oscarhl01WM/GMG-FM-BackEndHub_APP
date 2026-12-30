using System.Text.Json;
using Hub.Business.Activities;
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

public sealed class ActivityTrackingReportFilterTests
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    private sealed class Setup
    {
        public CoordinationBusinessAuthorizationTests.Fixture Auth { get; } = new();
        public Guid Actor { get; }
        public Guid First { get; } = Guid.NewGuid();
        public Guid Second { get; } = Guid.NewGuid();
        public Guid Route { get; } = Guid.NewGuid();
        public Guid Version { get; } = Guid.NewGuid();
        public Guid Activity { get; } = Guid.NewGuid();
        public Guid Type { get; } = Guid.NewGuid();
        public ActivityTrackingReportService Service { get; }
        public Setup()
        {
            Actor = Auth.AddAccount(UserRole.Coordination).Id;
            var now = DateTimeOffset.UtcNow;
            var store = new StudentCacheServiceTests.Store();
            var references = new[] { new StudentReference(First, "one", "contact"), new StudentReference(Second, "two", "contact") };
            void Add(StudentReference reference, string period, string owner)
            {
                store.Profiles[reference.Id] = new(reference.Id, 0, "contact") { State = "Activo", Archived = false,
                    Pipeline = "pipeline", Period = period, PeriodRead = true, PeriodFetchedAtUtc = now,
                    CoordinatorId = owner, DealState = StudentCacheComponentState.Available, DealFetchedAtUtc = now };
                store.Owners[owner] = new StudentCrmOwnerCacheRecord { OwnerId = owner, Name = owner,
                    State = StudentCacheComponentState.Available, FetchedAtUtc = now };
            }
            Add(references[0], "2026", "norte"); Add(references[1], "2027", "sur");
            var criterion = JsonSerializer.Serialize(new[] { new ActivityCriterion("passFail", null) }, Options);
            var template = JsonSerializer.Serialize(new ActivityTemplateView(1, [], [], []), Options);
            ReportAssignmentSnapshot Assignment(Guid business, Guid? version) => new(Guid.NewGuid(), business, Activity,
                "Curso", Type, "Tipo", version, criterion, template, null);
            var snapshot = new ActivityTrackingReportSnapshot([new(Version, Route, 1, "Ruta", true), new(Guid.NewGuid(), Route, 2, "Ruta nueva", true)],
                [new(Version, Activity, "Curso", Type, "Tipo")], [Assignment(First, Version), Assignment(Second, null)]);
            Service = new(new Directory(references), new StudentCacheService(store, TimeProvider.System, TimeSpan.FromHours(8), 50),
                new ReportAuthorization(Auth.Service, new BusinessBatchAuthorizationService(Auth.Service)), new Query(snapshot), new References());
        }
    }

    [Fact]
    public async Task PeriodAndCoordinationCombineWithoutSuppressingDefinedZeroRows()
    {
        var setup = new Setup();
        var page = await setup.Service.ListAsync(setup.Actor, new(Period: "2026", CoordinatorId: "token-sur"), default);
        var defined = Assert.Single(page.Items, row => row.RouteId == setup.Route);
        Assert.Equal(0, defined.Assigned);
        Assert.Contains(page.Filters.Periods, item => item.Value == "2027");
        Assert.Contains(page.Filters.Coordinators, item => item.Id == "token-sur");
        Assert.DoesNotContain(page.Filters.Coordinators, item => item.Id == "sur");
    }

    [Fact]
    public async Task RouteTypeAndWithoutRouteLimitRows()
    {
        var setup = new Setup();
        var direct = await setup.Service.ListAsync(setup.Actor, new(WithoutRoute: true), default);
        Assert.All(direct.Items, row => Assert.Null(row.RouteId));
        Assert.Equal(1, Assert.Single(direct.Items).Assigned);
        var none = await setup.Service.ListAsync(setup.Actor, new(RouteId: Guid.NewGuid()), default);
        Assert.Empty(none.Items);
        var byType = await setup.Service.ListAsync(setup.Actor, new(ActivityTypeId: setup.Type), default);
        Assert.Equal(2, byType.Items.Count);
    }

    [Fact]
    public async Task AllFourFiltersApplyTogetherAndRouteOptionUsesNewestVersionName()
    {
        var setup = new Setup();
        var page = await setup.Service.ListAsync(setup.Actor, new(Period: "2026", RouteId: setup.Route,
            ActivityTypeId: setup.Type, CoordinatorId: "token-norte"), default);
        var row = Assert.Single(page.Items);
        Assert.Equal(1, row.Assigned);
        Assert.Equal("Ruta nueva", row.RouteName);
        Assert.Equal("Ruta nueva", Assert.Single(page.Filters.Routes).Name);
        var none = await setup.Service.ListAsync(setup.Actor, new(Period: "2026", RouteId: setup.Route,
            ActivityTypeId: setup.Type, CoordinatorId: "token-sur"), default);
        Assert.Equal(0, Assert.Single(none.Items).Assigned);
    }

    [Fact]
    public async Task IncompatibleAndInvalidFiltersAreRejected()
    {
        var setup = new Setup();
        await Assert.ThrowsAsync<ArgumentException>(() => setup.Service.ListAsync(setup.Actor, new(RouteId: setup.Route, WithoutRoute: true), default));
        await Assert.ThrowsAsync<ArgumentException>(() => setup.Service.ListAsync(setup.Actor, new(RouteId: Guid.Empty), default));
        await Assert.ThrowsAsync<ArgumentException>(() => setup.Service.ListAsync(setup.Actor, new(CoordinatorId: "invalid"), default));
    }

    private sealed class Directory(IReadOnlyList<StudentReference> references) : IStudentDirectoryRepository
    {
        public Task<IReadOnlyList<StudentReference>> ListAsync(CancellationToken token) => Task.FromResult(references);
        public Task<StudentReference?> FindAsync(Guid id, CancellationToken token) => throw new NotSupportedException();
    }
    private sealed class Query(ActivityTrackingReportSnapshot snapshot) : IActivityTrackingReportQuery
    {
        public Task<ActivityTrackingReportSnapshot> ReadAsync(IReadOnlyList<Guid> ids, CancellationToken token) => Task.FromResult(snapshot);
    }
    private sealed class References : ICoordinationReferenceService
    {
        public string Protect(Guid actor, string owner) => "token-" + owner;
        public string? Unprotect(Guid actor, string token) => token.StartsWith("token-", StringComparison.Ordinal) ? token[6..] : null;
    }
}
