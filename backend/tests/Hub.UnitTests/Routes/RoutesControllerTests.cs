using System.Security.Claims;
using Hub.Api.Controllers;
using Hub.Business.Routes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Hub.UnitTests.Routes;

public sealed class RoutesControllerTests
{
    [Fact]
    public void RoutesAreRestrictedToTheTwoHubRoles()
    {
        var authorization = Assert.Single(typeof(RoutesController).GetCustomAttributes(typeof(AuthorizeAttribute), true));
        Assert.Equal("SuperAdmin,Coordination", Assert.IsType<AuthorizeAttribute>(authorization).Roles);
        var status = typeof(RoutesController).GetMethod(nameof(RoutesController.Status))!;
        Assert.Equal("SuperAdmin", Assert.Single(status.GetCustomAttributes(typeof(AuthorizeAttribute), true).Cast<AuthorizeAttribute>()).Roles);
    }

    [Theory]
    [InlineData("SuperAdmin")]
    [InlineData("Coordination")]
    public async Task BothRolesCanCopyWithoutAnAssignmentProvider(string role)
    {
        var store = new Store();
        var controller = Create(store, role);
        var input = new RouteCopyInput(Convert.ToBase64String(new byte[8]), "Copia",
            [new RouteActivityInput(Guid.NewGuid(), 1)], []);
        var result = await controller.Copy(Guid.NewGuid(), input, CancellationToken.None);
        Assert.IsType<CreatedAtActionResult>(result);
        Assert.True(store.Copied);
    }

    [Fact]
    public async Task CopyRejectsMissingActor()
    {
        var store = new Store();
        var controller = Create(store, null);
        Assert.IsType<UnauthorizedResult>(await controller.Copy(Guid.NewGuid(), null, CancellationToken.None));
        Assert.False(store.Copied);
    }

    [Fact]
    public async Task CatalogFailureIsSanitized()
    {
        var controller = Create(new Store { Fail = true }, "Coordination");
        var result = Assert.IsType<ObjectResult>(await controller.Types(CancellationToken.None));
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, result.StatusCode);
        Assert.DoesNotContain("secreto", result.Value!.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("SuperAdmin")]
    [InlineData("Coordination")]
    public async Task BothRolesCreateWithMinimalSelectors(string role)
    {
        var store = new Store { Placeholder = true };
        var controller = Create(store, role);
        var options = Assert.IsType<OkObjectResult>(await controller.Activities(CancellationToken.None));
        var activity = Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<RouteActivityOption>>(options.Value));
        Assert.True(activity.IsPlaceholder);
        var result = await controller.Create(new("Ruta", [new(Store.ActivityId, 1)], []), CancellationToken.None);
        Assert.IsType<CreatedAtActionResult>(result);
        Assert.True(store.Created);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CreationRejectsMissingActorAndForbiddenRepetition(bool placeholder)
    {
        var store = new Store { Placeholder = placeholder };
        var input = new RouteWriteInput("Ruta", [new(Store.ActivityId, 1), new(Store.ActivityId, 2)], []);
        Assert.IsType<UnauthorizedResult>(await Create(store, null).Create(input, CancellationToken.None));
        var conflict = Assert.IsType<ConflictObjectResult>(await Create(store, "Coordination").Create(input, CancellationToken.None));
        Assert.Contains("repetition_not_allowed", conflict.Value!.ToString());
        Assert.False(store.Created);
    }

    [Fact]
    public async Task CreationRejectsRequirementOfUnmarkedTypeAsConflict()
    {
        var store = new Store();
        var result = await Create(store, "Coordination").Create(new("Ruta", [], [new(Store.TypeId, 1)]), CancellationToken.None);
        var conflict = Assert.IsType<ConflictObjectResult>(result);
        Assert.Contains("requirement_not_allowed", conflict.Value!.ToString());
        Assert.False(store.Created);
    }

    [Theory]
    [InlineData("SuperAdmin")]
    [InlineData("Coordination")]
    public async Task CopyReturnsConflictWhenTypeWasDisabled(string role)
    {
        var store = new Store { CopyCode = "requirement_not_allowed" };
        var input = new RouteCopyInput(Convert.ToBase64String(new byte[8]), "Copia", [], [new(Store.TypeId, 1)]);
        var conflict = Assert.IsType<ConflictObjectResult>(await Create(store, role).Copy(Guid.NewGuid(), input, CancellationToken.None));
        Assert.Contains("requirement_not_allowed", conflict.Value!.ToString());
    }

    [Theory]
    [InlineData("not_found", 404)]
    [InlineData("stale_version", 409)]
    public async Task StatusReturnsDocumentedErrors(string code, int expected)
    {
        var controller = Create(new Store { StatusCode = code }, "SuperAdmin");
        var result = Assert.IsAssignableFrom<ObjectResult>(await controller.Status(Guid.NewGuid(),
            new(Convert.ToBase64String(new byte[8]), false), CancellationToken.None));
        Assert.Equal(expected, result.StatusCode);
    }

    private static RoutesController Create(Store store, string? role)
    {
        var controller = new RoutesController(store, new CreateRouteService(store), new RouteQueryService(store),
            new RouteStatusService(store), new CopyRouteVersionService(store));
        var context = new DefaultHttpContext();
        if (role is not null) context.User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()), new Claim(ClaimTypes.Role, role)], "test"));
        controller.ControllerContext = new ControllerContext { HttpContext = context };
        return controller;
    }

    private sealed class Store : IRouteStore
    {
        public static readonly Guid ActivityId = Guid.NewGuid();
        public static readonly Guid TypeId = Guid.NewGuid();
        public bool Copied { get; private set; }
        public bool Created { get; private set; }
        public bool Placeholder { get; init; }
        public string StatusCode { get; init; } = "not_found";
        public string CopyCode { get; init; } = "created";
        public bool Fail { get; init; }
        public Task<IReadOnlyList<RouteTypeOption>> GetTypesAsync(CancellationToken token) =>
            Fail ? throw new InvalidOperationException("secreto") : Task.FromResult<IReadOnlyList<RouteTypeOption>>([new(TypeId, "Tipo", Placeholder)]);
        public Task<IReadOnlyList<RouteActivityOption>> GetActivitiesAsync(CancellationToken token) => Task.FromResult<IReadOnlyList<RouteActivityOption>>([new(ActivityId, "Actividad", TypeId, "Tipo", Placeholder)]);
        public Task<IReadOnlyList<RouteVersionView>> ListAsync(bool inactive, CancellationToken token) => Task.FromResult<IReadOnlyList<RouteVersionView>>([]);
        public Task<RouteVersionView?> FindAsync(Guid id, CancellationToken token) => Task.FromResult<RouteVersionView?>(null);
        public Task<RouteCopyPreview?> PreviewAsync(Guid id, CancellationToken token) => Task.FromResult<RouteCopyPreview?>(null);
        public Task<RouteWriteResult> CreateAsync(Guid actor, RouteWriteInput input, CancellationToken token)
        {
            Created = true;
            var view = new RouteVersionView(Guid.NewGuid(), Guid.NewGuid(), 1, input.Name!, true, null, actor,
                DateTimeOffset.UtcNow, Convert.ToBase64String(new byte[8]), [], []);
            return Task.FromResult(new RouteWriteResult("created", view));
        }
        public Task<RouteWriteResult> CopyAsync(Guid actor, Guid id, RouteCopyInput input, CancellationToken token)
        {
            Copied = true;
            if (CopyCode != "created") return Task.FromResult(new RouteWriteResult(CopyCode));
            var view = new RouteVersionView(Guid.NewGuid(), Guid.NewGuid(), 2, "Copia", true, id, actor,
                DateTimeOffset.UtcNow, Convert.ToBase64String(new byte[8]), [], []);
            return Task.FromResult(new RouteWriteResult("created", view));
        }
        public Task<RouteWriteResult> SetStatusAsync(Guid id, RouteStatusInput input, CancellationToken token) => Task.FromResult(new RouteWriteResult(StatusCode));
    }
}
