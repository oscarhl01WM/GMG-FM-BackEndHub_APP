using System.Security.Claims;
using Hub.Api.Controllers;
using Hub.Business.Activities;
using Hub.Business.ActivityTypes;
using Hub.Models.ActivityTypes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Hub.UnitTests.Activities;

public sealed class ActivitiesControllerTests
{
    [Fact]
    public void ControllerRequiresSuperAdmin()
    {
        var attribute = Assert.Single(typeof(ActivitiesController).GetCustomAttributes(typeof(AuthorizeAttribute), true));
        Assert.Equal("SuperAdmin", Assert.IsType<AuthorizeAttribute>(attribute).Roles);
    }

    [Fact]
    public async Task SynchronizationRejectsMissingActor()
    {
        var controller = Create(new Catalog());
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };

        Assert.IsType<UnauthorizedResult>(await controller.Synchronize(CancellationToken.None));
    }

    [Fact]
    public async Task CatalogFailureDoesNotExposeDetails()
    {
        var controller = Create(new Catalog { FailList = true });

        var result = Assert.IsType<ObjectResult>(await controller.List(CancellationToken.None));

        Assert.Equal(StatusCodes.Status503ServiceUnavailable, result.StatusCode);
        Assert.DoesNotContain("secret", result.Value!.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task InvalidVersionIsRejectedBeforeSaving()
    {
        var catalog = new Catalog();
        var controller = Create(catalog);
        var context = new DefaultHttpContext();
        context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString())], "test"));
        controller.ControllerContext = new ControllerContext { HttpContext = context };

        var request = new UpdateActivityConfigurationRequest("not-base64", null, null);
        Assert.IsType<BadRequestObjectResult>(await controller.UpdateConfiguration(Guid.NewGuid(), request, CancellationToken.None));
        Assert.False(catalog.Updated);
    }

    [Fact]
    public async Task RejectsModularCriterionWithoutModulesWithActionableError()
    {
        var catalog = new Catalog();
        var controller = Create(catalog);
        var context = new DefaultHttpContext();
        context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString())], "test"));
        controller.ControllerContext = new ControllerContext { HttpContext = context };
        var request = new UpdateActivityConfigurationRequest(Convert.ToBase64String(new byte[8]), new ActivityTemplateView(1, [], [], []), new ActivityCriterion("modules", null));
        var error = Assert.IsType<BadRequestObjectResult>(await controller.UpdateConfiguration(Guid.NewGuid(), request, CancellationToken.None));
        Assert.Contains("modules_required", error.Value!.ToString());
        Assert.False(catalog.Updated);
    }

    [Theory]
    [InlineData("attendance", null)]
    [InlineData("passFail", null)]
    [InlineData("minimumGrade", 70)]
    public async Task RejectsModulesForNonModularCriteria(string kind, int? minimum)
    {
        var catalog = new Catalog();
        var controller = Create(catalog);
        var context = new DefaultHttpContext();
        context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString())], "test"));
        controller.ControllerContext = new ControllerContext { HttpContext = context };
        var template = new ActivityTemplateView(1, [], [new(Guid.NewGuid(), "Módulo", new("attendance", null))], []);
        var request = new UpdateActivityConfigurationRequest(Convert.ToBase64String(new byte[8]), template, new ActivityCriterion(kind, minimum is null ? null : (decimal)minimum.Value));

        var error = Assert.IsType<BadRequestObjectResult>(await controller.UpdateConfiguration(Guid.NewGuid(), request, CancellationToken.None));
        Assert.Contains("modules_not_allowed", error.Value!.ToString());
        Assert.False(catalog.Updated);
    }

    [Fact]
    public async Task ActiveAssignmentReturnsConflictWithActionableMessage()
    {
        var catalog = new Catalog { UpdateResult = ActivityConfigurationWriteResult.Assigned };
        var controller = Create(catalog);
        var context = new DefaultHttpContext();
        context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString())], "test"));
        controller.ControllerContext = new ControllerContext { HttpContext = context };
        var request = new UpdateActivityConfigurationRequest(Convert.ToBase64String(new byte[8]),
            new ActivityTemplateView(1, [], [], []), new ActivityCriterion("attendance", null));
        var result = Assert.IsType<ConflictObjectResult>(await controller.UpdateConfiguration(Guid.NewGuid(), request, default));
        Assert.Contains("activity_assigned", result.Value!.ToString());
    }

    private static ActivitiesController Create(Catalog catalog) =>
        new(catalog, new SynchronizeActivitiesService(new Types(), new Source(), new Store()));

    private sealed class Catalog : IActivityCatalogRepository
    {
        public bool FailList { get; init; }
        public ActivityConfigurationWriteResult UpdateResult { get; init; } = ActivityConfigurationWriteResult.Saved;
        public bool Updated { get; private set; }
        public Task<IReadOnlyList<ActivityListItem>> ListAsync(CancellationToken token) =>
            FailList ? throw new InvalidOperationException("secret") : Task.FromResult<IReadOnlyList<ActivityListItem>>([]);
        public Task<ActivityDetail?> FindAsync(Guid id, CancellationToken token) => Task.FromResult<ActivityDetail?>(null);
        public Task<ActivityConfigurationWriteResult> UpdateTemplateAsync(Guid id, byte[] version, ActivityTemplateView template,
            ActivityCriterion criterion, Guid actor, CancellationToken token)
        { Updated = true; return Task.FromResult(UpdateResult); }
        public Task<ActivityConfigurationWriteResult> UpdateAsync(Guid id, byte[] version, string properties, string criteria,
            Guid actor, CancellationToken token)
        { Updated = true; return Task.FromResult(ActivityConfigurationWriteResult.Saved); }
    }

    private sealed class Types : IActivityTypeRepository
    {
        public Task<IReadOnlyList<ActivityType>> ListAsync(CancellationToken token) => Task.FromResult<IReadOnlyList<ActivityType>>([]);
        public Task<ActivityType?> FindByIdAsync(Guid id, CancellationToken token) => throw new NotSupportedException();
        public Task<ActivityTypeWriteResult> CreateAsync(ActivityType item, IReadOnlyList<string> names, CancellationToken token) => throw new NotSupportedException();
        public Task<ActivityTypeWriteResult> UpdateConfigurationAsync(ActivityType item, byte[] version, IReadOnlyList<string> names, CancellationToken token) => throw new NotSupportedException();

        public Task<ActivityTypeWriteResult> UpdateAsync(ActivityType item, byte[] version, CancellationToken token) => throw new NotSupportedException();
    }
    private sealed class Source : IActivitySourceReader
    {
        public Task<ActivitySourceReadResult> ReadAsync(string name, string type, CancellationToken token) => throw new NotSupportedException();
    }
    private sealed class Store : IActivitySynchronizationStore
    {
        public Task<long> ReserveGenerationAsync(Guid id, CancellationToken token) => throw new NotSupportedException();
        public Task<ActivitySynchronizationApplyResult> ApplyWithCriterionAsync(Guid id, long generation, string expectedCriteria,
            IReadOnlyList<ActivitySourceOption> options, Guid actor, CancellationToken token) => throw new NotSupportedException();
        public Task<ActivitySynchronizationApplyResult> ApplyAsync(Guid id, long generation, IReadOnlyList<ActivitySourceOption> options, Guid actor, CancellationToken token) => throw new NotSupportedException();
    }
}
