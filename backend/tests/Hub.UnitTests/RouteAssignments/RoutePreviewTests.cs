using Hub.Business.Authorization;
using Hub.Business.RouteAssignments;
using Xunit;

namespace Hub.UnitTests.RouteAssignments;

public sealed class RoutePreviewTests
{
    private static readonly Guid Actor = Guid.NewGuid();
    private static readonly Guid Student = Guid.NewGuid();
    private static readonly Guid Activity = Guid.NewGuid();
    private static readonly Guid Type = Guid.NewGuid();
    private static readonly Guid Version = Guid.NewGuid();

    [Fact]
    public async Task ReviewKeepsAnIndependentCopyOfExplicitExclusions()
    {
        var excluded = new List<Guid> { Activity };
        var result = await Create(new Sources()).PreviewAsync(Request(excluded), CancellationToken.None);
        excluded.Clear();
        Assert.Equal(Activity, Assert.Single(result.ExcludedActivityIds));
        Assert.Equal(RouteUnitDisposition.Pending, Assert.Single(result.Match.Units).Disposition);
    }

    [Fact]
    public async Task ReviewUsesAuthoritativeCatalogAndReusesTheExistingAssignment()
    {
        var sources = new Sources();
        var existing = Candidate(Activity, approved: true);
        sources.Assignments = [existing];
        var result = await Create(sources).PreviewAsync(Request(), CancellationToken.None);
        var unit = Assert.Single(result.Match.Units);
        Assert.Equal(RouteUnitDisposition.Reuse, unit.Disposition);
        Assert.Equal(existing.AssignmentId, unit.ActivityAssignmentId);
        Assert.Equal("catalog-revision", result.CatalogRevisions[Activity]);
        Assert.Equal("assignments-revision", result.AssignmentsRevision);
    }

    [Theory]
    [InlineData(false, true, "route_activity_hidden")]
    [InlineData(true, false, "activity_configuration_invalid")]
    public async Task HiddenOrInvalidConcreteBlocksEvenWhenExcluded(bool visible, bool configured, string code)
    {
        var sources = new Sources { Catalog = [new(Activity, Type, visible, configured, "catalog-revision")] };
        var error = await Assert.ThrowsAsync<RoutePreviewException>(() =>
            Create(sources).PreviewAsync(Request([Activity]), CancellationToken.None));
        Assert.Equal(code, error.Code);
        Assert.Equal(0, sources.AssignmentCalls);
    }

    [Fact]
    public async Task ReviewOfOnlyRequirementsDoesNotRequireCatalogOrApprovalWithoutCandidates()
    {
        var sources = new Sources { VersionSnapshot = Route([], [new(Guid.NewGuid(), Type, 1)]) };
        var result = await Create(sources).PreviewAsync(Request(), CancellationToken.None);
        Assert.Equal(RouteUnitDisposition.Pending, Assert.Single(result.Match.Units).Disposition);
        Assert.Equal(0, sources.CatalogCalls);
    }

    [Fact]
    public async Task RequirementStaysPendingWhenExistingActivitiesAreAvailable()
    {
        var sources = new Sources { VersionSnapshot = Route([], [new(Guid.NewGuid(), Type, 1)]) };
        var older = Candidate(Guid.NewGuid(), approved: false);
        var approved = Candidate(Guid.NewGuid(), approved: true) with { AssignedAtUtc = older.AssignedAtUtc.AddDays(1) };
        sources.Assignments = [older, approved];

        var result = await Create(sources).PreviewAsync(Request(), CancellationToken.None);
        Assert.Equal(RouteUnitDisposition.Pending, Assert.Single(result.Match.Units).Disposition);
        Assert.Null(result.Match.Units[0].ActivityAssignmentId);
        Assert.Empty(result.Match.ApprovalRevisions);
    }

    [Fact]
    public async Task OldReviewWithAutomaticReservedLinkRequiresNewReview()
    {
        var candidate = Candidate(Guid.NewGuid(), true);
        var sources = new Sources { VersionSnapshot = Route([], [new(Guid.NewGuid(), Type, 1)]), Assignments = [candidate] };
        var current = await Create(sources).PreviewAsync(Request(), CancellationToken.None);
        var oldUnit = current.Match.Units[0] with { ActivityId = candidate.ActivityId,
            ActivityAssignmentId = candidate.AssignmentId, Disposition = RouteUnitDisposition.Reuse };
        var oldMatch = current.Match with { Units = [oldUnit], ApprovalRevisions = new Dictionary<Guid, string> { [candidate.AssignmentId] = "old" } };
        var reviewed = current with { Match = oldMatch };
        Assert.Equal("business_changed", new RouteConfirmationValidator().Validate(new(Actor, reviewed, current, true, null, false)).Code);
    }

    [Fact]
    public async Task ReservedUnitDoesNotNeedApprovalWithOrWithoutExclusions()
    {
        var candidate = Candidate(Guid.NewGuid(), approved: true);
        var sources = new Sources { VersionSnapshot = Route([], [new(Guid.NewGuid(), Type, 1)]), Assignments = [candidate] };
        var withoutExclusion = await Create(sources).PreviewAsync(Request(), CancellationToken.None);
        Assert.Equal(RouteUnitDisposition.Pending, Assert.Single(withoutExclusion.Match.Units).Disposition);
        var result = await Create(sources).PreviewAsync(Request([candidate.ActivityId]), CancellationToken.None);
        Assert.Equal(RouteUnitDisposition.Pending, Assert.Single(result.Match.Units).Disposition);
    }

    [Fact]
    public async Task UnauthorizedOrUnknownBusinessNeverReadsRouteOrAssignments()
    {
        var denied = new Sources { Allowed = false };
        var error = await Assert.ThrowsAsync<RoutePreviewException>(() => Create(denied).PreviewAsync(Request(), CancellationToken.None));
        Assert.Equal("permission_denied", error.Code);
        Assert.Equal(0, denied.RouteCalls);
        Assert.Equal(0, denied.AssignmentCalls);

        var unknown = new Sources { Context = null };
        error = await Assert.ThrowsAsync<RoutePreviewException>(() => Create(unknown).PreviewAsync(Request(), CancellationToken.None));
        Assert.Equal("business_unavailable", error.Code);
        Assert.Equal(0, unknown.RouteCalls);
    }

    [Fact]
    public async Task MissingCatalogOrInactiveRouteFailsClosed()
    {
        var missing = new Sources { Catalog = [] };
        var error = await Assert.ThrowsAsync<RoutePreviewException>(() => Create(missing).PreviewAsync(Request(), CancellationToken.None));
        Assert.Equal("catalog_unavailable", error.Code);
        var inactive = new Sources { VersionSnapshot = Route([Unit()], []) with { IsActive = false } };
        error = await Assert.ThrowsAsync<RoutePreviewException>(() => Create(inactive).PreviewAsync(Request(), CancellationToken.None));
        Assert.Equal("route_inactive", error.Code);
    }

    [Fact]
    public async Task EmptyOrDuplicatedRouteFailsBeforeReadingAssignments()
    {
        var empty = new Sources { VersionSnapshot = Route([], []) };
        var error = await Assert.ThrowsAsync<RoutePreviewException>(() => Create(empty).PreviewAsync(Request(), CancellationToken.None));
        Assert.Equal("empty_route", error.Code);
        Assert.Equal(0, empty.AssignmentCalls);

        var duplicate = new Sources { VersionSnapshot = Route([Unit(), Unit() with { Position = 2 }], []) };
        error = await Assert.ThrowsAsync<RoutePreviewException>(() => Create(duplicate).PreviewAsync(Request(), CancellationToken.None));
        Assert.Equal("duplicate_route_activity", error.Code);
        Assert.Equal(0, duplicate.AssignmentCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RejectsUnitsThatBelongToAnotherVersion(bool requirement)
    {
        var route = Route([Unit()], [new(Guid.NewGuid(), Type, 1)]);
        var foreignRoute = requirement
            ? route with { Requirements = [route.Requirements[0] with { RouteVersionId = Guid.NewGuid() }] }
            : route with { Activities = [route.Activities[0] with { RouteVersionId = Guid.NewGuid() }] };
        var sources = new Sources { VersionSnapshot = foreignRoute };
        var error = await Assert.ThrowsAsync<RoutePreviewException>(() => Create(sources).PreviewAsync(Request(), CancellationToken.None));
        Assert.Equal("invalid_route_unit", error.Code);
        Assert.Equal(0, sources.CatalogCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HiddenInvalidConcreteBlocksEvenIfAlreadyAssignedAndExcluded(bool excluded)
    {
        var sources = new Sources { Catalog = [new(Activity, Type, false, false, "revision")] };
        sources.Assignments = [Candidate(Activity, true)];
        var error = await Assert.ThrowsAsync<RoutePreviewException>(() =>
            Create(sources).PreviewAsync(Request(excluded ? [Activity] : []), CancellationToken.None));
        Assert.Equal("route_activity_hidden", error.Code);
        Assert.Equal(0, sources.AssignmentCalls);
    }

    [Fact]
    public async Task RequirementRemainsPendingWhenNoCandidateIsApproved()
    {
        var sources = new Sources { VersionSnapshot = Route([], [new(Guid.NewGuid(), Type, 1)]) };
        var older = Candidate(Guid.NewGuid(), false);
        var newer = Candidate(Guid.NewGuid(), false) with { AssignedAtUtc = older.AssignedAtUtc.AddDays(1) };
        sources.Assignments = [newer, older];
        var result = await Create(sources).PreviewAsync(Request(), CancellationToken.None);
        Assert.Equal(RouteUnitDisposition.Pending, Assert.Single(result.Match.Units).Disposition);
    }

    [Fact]
    public async Task UnknownOrHistoricalBusinessDoesNotAuthorizeOrReadRoute()
    {
        foreach (var state in new[] { BusinessLifecycleState.Unknown, BusinessLifecycleState.Graduated })
        {
            var sources = new Sources { Context = new(Student, state, null, "revision") };
            var error = await Assert.ThrowsAsync<RoutePreviewException>(() => Create(sources).PreviewAsync(Request(), CancellationToken.None));
            Assert.Equal(state == BusinessLifecycleState.Unknown ? "business_unavailable" : "business_ineligible", error.Code);
            Assert.Equal(0, sources.RouteCalls);
        }
    }

    [Fact]
    public async Task CandidateFromAnotherBusinessFailsBeforeApprovalIsRead()
    {
        var sources = new Sources { VersionSnapshot = Route([], [new(Guid.NewGuid(), Type, 1)]) };
        sources.Assignments = [Candidate(Guid.NewGuid(), true) with { StudentId = Guid.NewGuid() }];
        var error = await Assert.ThrowsAsync<RoutePreviewException>(() => Create(sources).PreviewAsync(Request(), CancellationToken.None));
        Assert.Equal("business_mismatch", error.Code);
    }

    [Fact]
    public async Task ExistingCandidateDoesNotRequireAuthoritativeApproval()
    {
        var sources = new Sources { VersionSnapshot = Route([], [new(Guid.NewGuid(), Type, 1)]) };
        sources.Assignments = [Candidate(Guid.NewGuid(), true)];
        var result = await Create(sources).PreviewAsync(Request(), CancellationToken.None);
        Assert.Equal(RouteUnitDisposition.Pending, Assert.Single(result.Match.Units).Disposition);
    }

    [Fact]
    public async Task ConcreteCandidateIsReservedBeforeApprovalForRequirements()
    {
        var sources = new Sources { VersionSnapshot = Route([Unit()], [new(Guid.NewGuid(), Type, 1)]) };
        var concrete = Candidate(Activity, true);
        sources.Assignments = [concrete];
        var result = await Create(sources).PreviewAsync(Request(), CancellationToken.None);
        Assert.Equal(concrete.AssignmentId, result.Match.Units[0].ActivityAssignmentId);
        Assert.Equal(RouteUnitDisposition.Pending, result.Match.Units[1].Disposition);
    }

    private static RoutePreviewRequest Request(IReadOnlyCollection<Guid>? excluded = null) =>
        new(Actor, Student, Version, excluded ?? []);
    private static ConcreteRouteUnit Unit() => new(Guid.NewGuid(), Activity, Type, 1, true, true);
    private static RouteVersionSnapshot Route(IReadOnlyList<ConcreteRouteUnit> activities, IReadOnlyList<RouteRequirementUnit> requirements) =>
        new(Guid.NewGuid(), Version, 1, "Ruta", true, "version-1",
            activities.Select(x => x with { RouteVersionId = Version }).ToArray(),
            requirements.Select(x => x with { RouteVersionId = Version }).ToArray());
    private static ExistingActivityCandidate Candidate(Guid activity, bool approved) =>
        new(Guid.NewGuid(), Student, activity, Type, DateTimeOffset.UtcNow, true, true, new(approved, "untrusted"));
    private static RoutePreviewService Create(Sources sources) =>
        new(sources, sources, sources, sources, sources, new RouteMatchingService());

    private sealed class Sources : IAssignmentBusinessContextSource, IRouteAssignmentPreviewAuthorizer,
        IRouteAssignmentVersionSource, IRouteAssignmentCatalogSource, IExistingActivityAssignmentSource
    {
        public AssignmentBusinessContext? Context { get; init; } = new(Student, BusinessLifecycleState.Active, null, "business-revision");
        public bool Allowed { get; init; } = true;
        public RouteVersionSnapshot VersionSnapshot { get; init; } = Route([Unit()], []);
        public IReadOnlyList<AssignmentCatalogActivity> Catalog { get; init; } = [new(Activity, Type, true, true, "catalog-revision")];
        public IReadOnlyList<ExistingActivityCandidate> Assignments { get; set; } = [];
        public int RouteCalls { get; private set; }
        public int CatalogCalls { get; private set; }
        public int AssignmentCalls { get; private set; }
        public Task<AssignmentBusinessContext?> FindCurrentAsync(Guid actorId, Guid studentId, CancellationToken token)
        {
            Assert.Equal(Actor, actorId);
            Assert.Equal(Student, studentId);
            return Task.FromResult(Context);
        }
        public Task<bool> CanReviewAsync(Guid actorId, AssignmentBusinessContext context, CancellationToken token) => Task.FromResult(Allowed);
        public Task<RouteVersionSnapshot?> FindAsync(Guid versionId, CancellationToken token)
        { RouteCalls++; return Task.FromResult<RouteVersionSnapshot?>(VersionSnapshot); }
        public Task<IReadOnlyList<AssignmentCatalogActivity>> FindAsync(IReadOnlyCollection<Guid> ids, CancellationToken token)
        { CatalogCalls++; return Task.FromResult(Catalog); }
        public Task<ExistingAssignmentsSnapshot> FindActiveAsync(Guid studentId, CancellationToken token)
        { AssignmentCalls++; return Task.FromResult(new ExistingAssignmentsSnapshot(Student, Assignments, "assignments-revision")); }
    }
}
