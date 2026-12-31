using Hub.Business.ActivityResults;
using Hub.Business.RouteAssignments;
using Hub.Repositories.Persistence;
using Hub.Repositories.RouteAssignments;
using Hub.UnitTests.Authorization;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Hub.UnitTests.Reports;

public sealed class ReportRouteProgressSnapshotTests
{
    [Fact]
    public async Task SnapshotReadFailsClosedWithoutSqlServerTransaction()
    {
        var options = new DbContextOptionsBuilder<HubDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new HubDbContext(options);
        var fixture = new CoordinationBusinessAuthorizationTests.Fixture();
        IRouteProgressSnapshotSource source = new SqlRouteProgressSource(
            db, fixture.Service, new Session(), new Guard(), new Evidence());

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            source.ReadForSnapshotAsync(Guid.NewGuid(), [Guid.NewGuid()], default));
    }

    private sealed class Session : IActivityResultSessionValidator
    {
        public Task<bool> IsValidAsync(Guid actorId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
    private sealed class Guard : ISyncCapabilityStateReader
    {
        public Task<SyncCapabilityState> ReadLockedAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }
    private sealed class Evidence : ISyncEvidenceReader
    {
        public Task<SyncEvidenceReadResult> ReadAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
