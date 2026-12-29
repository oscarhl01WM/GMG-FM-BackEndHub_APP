using Hub.Business.Activities;
using Hub.Business.RouteAssignments;
using Xunit;

namespace Hub.UnitTests.RouteAssignments;

public sealed class AssignmentCatalogSourceTests
{
    [Fact]
    public async Task ReadsAuthoritativeConfigurationVisibilityAndRevisionIncludingHiddenActivities()
    {
        var ready = Detail(true, "ready");
        var hidden = Detail(false, "pending_configuration");
        var repository = new Catalog([ready, hidden]);
        var result = await new AssignmentCatalogSource(repository).FindAsync([ready.Id, hidden.Id, ready.Id], CancellationToken.None);
        Assert.Equal(2, result.Count);
        Assert.Equal(ready.Version, result[0].Revision);
        Assert.True(result[0].HasValidConfiguration);
        Assert.False(result[1].AvailableForSelection);
        Assert.False(result[1].HasValidConfiguration);
        Assert.Equal(new[] { ready.Id, hidden.Id }, repository.ReadIds);
    }

    [Fact]
    public async Task MissingOrUnknownConfigurationCannotBecomeValid()
    {
        var unknown = Detail(true, "unknown_status");
        var result = await new AssignmentCatalogSource(new Catalog([unknown])).FindAsync([unknown.Id, Guid.NewGuid()], CancellationToken.None);
        Assert.False(Assert.Single(result).HasValidConfiguration);
    }

    [Fact]
    public async Task CancellationIsPropagatedAndEmptyInputDoesNotReadCatalog()
    {
        var repository = new Catalog([]);
        Assert.Empty(await new AssignmentCatalogSource(repository).FindAsync([], CancellationToken.None));
        Assert.Empty(repository.ReadIds);
        using var source = new CancellationTokenSource();
        source.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new AssignmentCatalogSource(repository).FindAsync([Guid.NewGuid()], source.Token));
    }

    private static ActivityDetail Detail(bool visible, string status) => new(Guid.NewGuid(), Guid.NewGuid(), "Tipo", "Actividad",
        visible, [], [], "revision", Guid.NewGuid(), DateTimeOffset.UtcNow, null, null) { ConfigurationStatus = status };

    private sealed class Catalog(IReadOnlyList<ActivityDetail> items) : IActivityCatalogRepository
    {
        public List<Guid> ReadIds { get; } = [];
        public Task<ActivityDetail?> FindAsync(Guid id, CancellationToken token)
        { token.ThrowIfCancellationRequested(); ReadIds.Add(id); return Task.FromResult(items.SingleOrDefault(x => x.Id == id)); }
        public Task<IReadOnlyList<ActivityListItem>> ListAsync(CancellationToken token) => throw new NotSupportedException();
        public Task<ActivityConfigurationWriteResult> UpdateTemplateAsync(Guid id, byte[] version, ActivityTemplateView template,
            ActivityCriterion criterion, Guid actorId, CancellationToken token) => throw new NotSupportedException();
        public Task<ActivityConfigurationWriteResult> UpdateAsync(Guid id, byte[] version, string specialProperties,
            string criteria, Guid actorId, CancellationToken token) => throw new NotSupportedException();
    }
}
