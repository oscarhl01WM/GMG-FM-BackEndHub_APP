using Hub.Business.Authorization;
using Hub.Business.RouteAssignments;
using Hub.Models.Enums;
using Xunit;

namespace Hub.UnitTests.RouteAssignments;

public sealed class ManualRouteLinkServiceTests
{
    [Fact]
    public async Task MissingSourceFailsClosedBeforeReadingRoute()
    {
        var fixture = new Fixture();
        var result = await new ManualRouteLinkService(fixture, [], fixture).ChangeAsync(fixture.Request(), default);
        Assert.Equal("authorization_unavailable", result);
        Assert.False(fixture.RouteRead);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LinkAndUnlinkUseServerResolvedStudentInsideAuthorization(bool link)
    {
        var fixture = new Fixture();
        var request = fixture.Request() with { ActivityAssignmentId = link ? Guid.NewGuid() : null };
        Assert.Equal("applied", await fixture.Service().ChangeAsync(request, default));
        Assert.Equal(fixture.Student, fixture.StagedStudent);
        Assert.Equal(request, fixture.StagedRequest);
        Assert.True(fixture.AuthorizedBeforeStage);
    }

    [Fact]
    public async Task DeniedMutationDoesNotStageChanges()
    {
        var fixture = new Fixture { Allowed = false };
        Assert.Equal("permission_denied", await fixture.Service().ChangeAsync(fixture.Request(), default));
        Assert.Null(fixture.StagedRequest);
    }

    [Fact]
    public async Task ChangedVersionIsReturnedAsConflictWithoutSuccess()
    {
        var fixture = new Fixture { Conflict = "route_changed" };
        Assert.Equal("route_changed", await fixture.Service().ChangeAsync(fixture.Request(), default));
    }

    [Fact]
    public async Task BusinessMismatchFailsClosed()
    {
        var fixture = new Fixture { MismatchedBusiness = true };
        Assert.Equal("authorization_unavailable", await fixture.Service().ChangeAsync(fixture.Request(), default));
        Assert.Null(fixture.StagedRequest);
    }

    [Fact]
    public async Task NewActivityRequiresCatalogRevisionAndCannotBeCombinedWithExistingAssignment()
    {
        var fixture = new Fixture();
        var request = fixture.Request() with { ActivityAssignmentId = null, NewActivityId = Guid.NewGuid(), ExpectedCatalogVersion = "catalog-v1" };
        Assert.Equal("applied", await fixture.Service().ChangeAsync(request, default));
        Assert.Equal(request, fixture.StagedRequest);
        Assert.Equal("invalid_input", await fixture.Service().ChangeAsync(request with { ExpectedCatalogVersion = null }, default));
        Assert.Equal("invalid_input", await fixture.Service().ChangeAsync(request with { ActivityAssignmentId = Guid.NewGuid() }, default));
    }

    [Fact]
    public async Task NewActivityDoesNotGetStagedWithoutPermission()
    {
        var fixture = new Fixture { Allowed = false };
        var request = fixture.Request() with { ActivityAssignmentId = null, NewActivityId = Guid.NewGuid(), ExpectedCatalogVersion = "v1" };
        Assert.Equal("permission_denied", await fixture.Service().ChangeAsync(request, default));
        Assert.Null(fixture.StagedRequest);
    }

    private sealed class Fixture : IManualRouteLinkRepository, IAssignmentBusinessContextSource, IRouteAssignmentMutationAuthorizer
    {
        public Guid Student { get; } = Guid.NewGuid();
        public bool Allowed { get; init; } = true;
        public bool MismatchedBusiness { get; init; }
        public string? Conflict { get; init; }
        public bool RouteRead { get; private set; }
        public bool AuthorizedBeforeStage { get; private set; }
        public Guid StagedStudent { get; private set; }
        public ManualRouteLinkRequest? StagedRequest { get; private set; }
        public ManualRouteLinkService Service() => new(this, [this], this);
        public ManualRouteLinkRequest Request() => new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "version", Guid.NewGuid());
        public Task<Guid?> FindStudentIdAsync(Guid id, CancellationToken token) { RouteRead = true; return Task.FromResult<Guid?>(Student); }
        public Task<AssignmentBusinessContext?> FindCurrentAsync(Guid actor, Guid student, CancellationToken token) =>
            Task.FromResult<AssignmentBusinessContext?>(new(MismatchedBusiness ? Guid.NewGuid() : Student, BusinessLifecycleState.Active, null, "revision"));
        public Task StageAsync(ManualRouteLinkRequest request, Guid student, CancellationToken token)
        {
            if (Conflict is not null) throw new RouteLinkingException(Conflict);
            Assert.True(AuthorizedBeforeStage);
            StagedRequest = request; StagedStudent = student;
            return Task.CompletedTask;
        }
        public async Task<RouteMutationAuthorizationResult<T>> ExecuteAsync<T>(Guid actor, AssignmentBusinessContext business,
            Func<CancellationToken, Task<T>> mutation, CancellationToken token)
        {
            if (!Allowed) return new(new(false, AuthorizationBasis.Denied, AuthorizationReasonCode.NoApplicablePermission), default);
            AuthorizedBeforeStage = true;
            return new(new(true, AuthorizationBasis.SuperAdmin, AuthorizationReasonCode.Allowed), await mutation(token));
        }
        public Task<RouteMutationAuthorizationResult<T>> ExecuteWithDenialResultAsync<T>(Guid actor, AssignmentBusinessContext business,
            RouteDenialOperationRequest request, Func<CancellationToken, Task<T>> mutation, CancellationToken token) => throw new NotSupportedException();
        public Task<RouteMutationAuthorizationResult<T>> ExecuteConfirmationAsync<T>(Guid actor, AssignmentBusinessContext business,
            RouteDenialOperationRequest request, Func<CancellationToken, Task<RouteAuthorizedWork<T>>> work, CancellationToken token) => throw new NotSupportedException();
    }
}
