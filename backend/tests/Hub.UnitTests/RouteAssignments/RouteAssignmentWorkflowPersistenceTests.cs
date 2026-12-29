using Hub.Business.RouteAssignments;
using Hub.Business.Authorization;
using Hub.Models.RouteAssignments;
using Hub.Repositories.Persistence;
using Hub.Repositories.RouteAssignments;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Hub.UnitTests.RouteAssignments;

public sealed class RouteAssignmentWorkflowPersistenceTests
{
    [Fact]
    public async Task PreviewRoundTripsForItsActorAndDoesNotExposeItToAnother()
    {
        await using var db = InMemory();
        var repository = new RoutePreviewRepository(db);
        var actor = Guid.NewGuid();
        var previewId = Guid.NewGuid();
        var draft = Draft(actor, Guid.NewGuid(), Guid.NewGuid());
        await repository.CreateAsync(previewId, actor, [draft], DateTimeOffset.UtcNow, default);
        var saved = await repository.FindAsync(previewId, actor, default);
        Assert.NotNull(saved);
        var restored = Assert.Single(saved.Businesses);
        Assert.Equal(draft.ActorId, restored.ActorId);
        Assert.Equal(draft.StudentId, restored.StudentId);
        Assert.Equal(draft.Match.Units, restored.Match.Units);
        Assert.Equal(draft.Match.ApprovalRevisions, restored.Match.ApprovalRevisions);
        Assert.Null(await repository.FindAsync(previewId, Guid.NewGuid(), default));
    }

    [Fact]
    public async Task PreviewRejectsAnotherActorDuplicateBusinessesAndUnrelatedPendingChanges()
    {
        await using var db = InMemory();
        var repository = new RoutePreviewRepository(db);
        var actor = Guid.NewGuid();
        var draft = Draft(actor, Guid.NewGuid(), Guid.NewGuid());
        await Assert.ThrowsAsync<ArgumentException>(() =>
            repository.CreateAsync(Guid.NewGuid(), Guid.NewGuid(), [draft], DateTimeOffset.UtcNow, default));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            repository.CreateAsync(Guid.NewGuid(), actor, [draft, draft], DateTimeOffset.UtcNow, default));
        db.RoutePreviews.Add(new RoutePreviewRow { Id = Guid.NewGuid(), ActorId = actor, RouteVersionId = Guid.NewGuid() });
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            repository.CreateAsync(Guid.NewGuid(), actor, [draft], DateTimeOffset.UtcNow, default));
    }

    [Fact]
    public async Task PreviewPersistsOmittedBusinessesWithoutInventingDrafts()
    {
        await using var db = InMemory();
        var repository = new RoutePreviewRepository(db);
        var actor = Guid.NewGuid(); var routeVersion = Guid.NewGuid(); var preview = Guid.NewGuid();
        var draft = Draft(actor, Guid.NewGuid(), routeVersion);
        var omitted = new RoutePreviewOmission(Guid.NewGuid(), "business_ineligible");
        await repository.CreateWithOmissionsAsync(preview, actor, routeVersion, [draft], [omitted], DateTimeOffset.UtcNow, default);
        var saved = await repository.FindAsync(preview, actor, default);
        Assert.Equal(draft.StudentId, Assert.Single(saved!.Businesses).StudentId);
        Assert.Equal(omitted, Assert.Single(saved.Omissions!));
        Assert.Null(await repository.FindAsync(preview, Guid.NewGuid(), default));
    }

    [Fact]
    public async Task RetrievingPreviewRechecksCurrentBusinessAuthorization()
    {
        await using var db = InMemory();
        var repository = new RoutePreviewRepository(db);
        var actor = Guid.NewGuid();
        var draft = Draft(actor, Guid.NewGuid(), Guid.NewGuid());
        var previewId = Guid.NewGuid();
        await repository.CreateAsync(previewId, actor, [draft], DateTimeOffset.UtcNow, default);
        var source = new CurrentBusinessSource();
        var service = new DurableRoutePreviewService(null!, repository, source, source);
        Assert.NotNull(await service.FindAsync(previewId, actor, default));
        source.Allowed = false;
        var denied = await Assert.ThrowsAsync<RoutePreviewException>(() => service.FindAsync(previewId, actor, default));
        Assert.Equal("permission_denied", denied.Code);
        Assert.Null(await service.FindAsync(previewId, Guid.NewGuid(), default));
        source.Missing = true;
        var unavailable = await Assert.ThrowsAsync<RoutePreviewException>(() => service.FindAsync(previewId, actor, default));
        Assert.Equal("business_unavailable", unavailable.Code);
    }

    [Fact]
    public async Task OperationRequiresTransactionBeforeAcquiringOrStaging()
    {
        var options = new DbContextOptionsBuilder<HubDbContext>()
            .UseSqlServer("Server=127.0.0.1;Database=Unused;Integrated Security=true;TrustServerCertificate=true").Options;
        await using var db = new HubDbContext(options);
        var repository = new RouteAssignmentOperationRepository(db);
        var actor = Guid.NewGuid();
        var operation = new RouteAssignmentOperation(Guid.NewGuid(), Guid.NewGuid(), actor, "key", "content", [Guid.NewGuid()]);
        var find = await Assert.ThrowsAsync<InvalidOperationException>(() => repository.FindForUpdateAsync(actor, "key", default));
        var stage = await Assert.ThrowsAsync<InvalidOperationException>(() => repository.StageAsync(operation, default));
        Assert.Contains("transacción", find.Message);
        Assert.Contains("transacción", stage.Message);
        Assert.False(db.ChangeTracker.HasChanges());
    }

    private static HubDbContext InMemory() => new(new DbContextOptionsBuilder<HubDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static RoutePreviewDraft Draft(Guid actor, Guid student, Guid version) =>
        new(actor, student, version, "route", "business", "assignments", new Dictionary<Guid, string>(),
            new RouteMatchResult([new RouteUnitProposal(RouteUnitKind.Requirement, Guid.NewGuid(), 1, null, null,
                RouteUnitDisposition.Pending)], new Dictionary<Guid, string> { [Guid.NewGuid()] = "approval" }), []);

    private sealed class CurrentBusinessSource : IAssignmentBusinessContextSource, IRouteAssignmentPreviewAuthorizer
    {
        public bool Allowed { get; set; } = true;
        public bool Missing { get; set; }
        public Task<AssignmentBusinessContext?> FindCurrentAsync(Guid actorId, Guid studentId, CancellationToken token) =>
            Task.FromResult<AssignmentBusinessContext?>(Missing ? null :
                new AssignmentBusinessContext(studentId, BusinessLifecycleState.Active, null, "current"));
        public Task<bool> CanReviewAsync(Guid actorId, AssignmentBusinessContext context, CancellationToken token) =>
            Task.FromResult(Allowed);
    }
}
