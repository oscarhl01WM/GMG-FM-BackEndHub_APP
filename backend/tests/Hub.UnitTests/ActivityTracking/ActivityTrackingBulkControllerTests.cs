using System.Security.Claims;
using System.Text.Json;
using Hub.Api.Controllers;
using Hub.Business.ActivityTracking;
using Hub.Business.ActivityResults;
using Hub.Business.RouteAssignments;
using Hub.Repositories.ActivityTracking;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Hub.UnitTests.ActivityTracking;

public sealed class ActivityTrackingBulkControllerTests
{
    [Fact]
    public async Task SelectionBindingCannotBeUsedByAnotherSession()
    {
        var service = new FakeService();
        var actor = Guid.NewGuid(); var session = Guid.NewGuid(); var id = Guid.NewGuid();
        var controller = Controller(service, actor, session);
        var inspected = Assert.IsType<OkObjectResult>(await controller.Inspect(new([id]), default));
        var binding = Assert.IsType<string>(inspected.Value!.GetType().GetProperty("binding")!.GetValue(inspected.Value));
        var request = new BulkCriterionRequest([new(id, "none")], "minimumGrade", JsonSerializer.SerializeToElement(80), Binding: binding);
        Assert.IsType<OkObjectResult>(await controller.Preview(request, default));
        controller.ControllerContext.HttpContext.User = Principal(actor, Guid.NewGuid());
        Assert.IsType<ConflictObjectResult>(await controller.Save(request, default));
        Assert.Equal(0, service.Saves);
        Assert.IsType<ConflictObjectResult>(await controller.Inspect(new([id], binding), default));
    }

    [Fact]
    public async Task MissingSessionOrBindingCannotStartAnOperation()
    {
        var service = new FakeService(); var id = Guid.NewGuid();
        var controller = Controller(service, Guid.NewGuid(), Guid.NewGuid());
        var request = new BulkCriterionRequest([new(id, "none")], "minimumGrade", JsonSerializer.SerializeToElement(80));
        Assert.IsType<ConflictObjectResult>(await controller.Save(request, default));
        controller.ControllerContext.HttpContext.User = new ClaimsPrincipal();
        Assert.IsType<UnauthorizedResult>(await controller.Inspect(new([id]), default));
        Assert.Equal(0, service.Saves);
    }

    [Fact]
    public async Task IncompatibleOrDuplicateRowsAreRejectedBeforeAnyWrite()
    {
        var first = Guid.NewGuid(); var second = Guid.NewGuid(); var actor = Guid.NewGuid();
        var mutation = new RecordingMutation();
        await using var provider = new ServiceCollection().AddSingleton<IActivityResultQuery>(new MixedQuery(first, second))
            .AddSingleton<IBulkActivityResultMutationAuthorizer>(mutation).BuildServiceProvider();
        var controller = Controller(new ActivityTrackingBulkService(provider.GetRequiredService<IServiceScopeFactory>()), actor, Guid.NewGuid());
        var inspected = Assert.IsType<OkObjectResult>(await controller.Inspect(new([first, second]), default));
        var binding = Assert.IsType<string>(inspected.Value!.GetType().GetProperty("binding")!.GetValue(inspected.Value));
        var value = JsonSerializer.SerializeToElement(80);
        Assert.IsType<BadRequestObjectResult>(await controller.Save(new([new(first, "none"), new(second, "none")], "minimumGrade", value, Binding: binding), default));
        Assert.IsType<BadRequestObjectResult>(await controller.Save(new([new(first, "none"), new(first, "none")], "minimumGrade", value, Binding: binding), default));
        Assert.Equal(0, mutation.Calls);
    }

    private static ActivityTrackingBulkController Controller(IActivityTrackingBulkService service, Guid actor, Guid session) => new(service, new EphemeralDataProtectionProvider())
    { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = Principal(actor, session) } } };
    private static ClaimsPrincipal Principal(Guid actor, Guid session) => new(new ClaimsIdentity(
        [new Claim(ClaimTypes.NameIdentifier, actor.ToString()), new Claim("sid", session.ToString())], "test"));
    private sealed class FakeService : IActivityTrackingBulkService
    {
        public int Saves { get; private set; }
        public Task<IReadOnlyList<BulkTrackingItem>> InspectAsync(Guid actorId, BulkSelectionRequest request, CancellationToken token) => Task.FromResult<IReadOnlyList<BulkTrackingItem>>([]);
        public Task<IReadOnlyList<BulkTrackingItem>> PreviewAsync(Guid actorId, BulkCriterionRequest request, CancellationToken token) => Task.FromResult<IReadOnlyList<BulkTrackingItem>>([]);
        public Task<IReadOnlyList<BulkTrackingItem>> SaveAsync(Guid actorId, BulkCriterionRequest request, CancellationToken token) { Saves++; return Task.FromResult<IReadOnlyList<BulkTrackingItem>>([]); }
    }
    private sealed class MixedQuery(Guid first, Guid second) : IActivityResultQuery
    {
        public Task<ActivityResultQueryResult> FindAsync(Guid actorId, Guid assignmentId, CancellationToken token)
        {
            var kind = assignmentId == first ? "minimumGrade" : assignmentId == second ? "attendance" : "modules";
            var detail = new ActivityResultDetail(assignmentId, Guid.NewGuid(), Guid.NewGuid(), "Actividad", new(kind, kind == "minimumGrade" ? 70 : null),
                new(1, [], [], []), new(null, [], []), new("pending", [], false), "none", true, false, null, []);
            return Task.FromResult(new ActivityResultQueryResult("ok", detail));
        }
        public Task<ActivityResultQueryResult> EvaluateAsync(Guid actorId, Guid assignmentId, ActivityResultProposal proposal, CancellationToken token) => throw new NotSupportedException();
    }
    private sealed class RecordingMutation : IBulkActivityResultMutationAuthorizer
    {
        public int Calls { get; private set; }
        public Task<RouteMutationAuthorizationResult<ActivityResultSaved>> SaveAsync(Guid actorId, Guid assignmentId, string version,
            ActivityResultValues values, bool correctionConfirmed, CancellationToken token)
        { Calls++; throw new InvalidOperationException("No debe escribirse ninguna fila."); }
    }
}
