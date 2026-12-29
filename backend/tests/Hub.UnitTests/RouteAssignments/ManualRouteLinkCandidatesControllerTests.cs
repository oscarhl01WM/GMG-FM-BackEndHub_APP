using Hub.Business.RouteAssignments;
using Hub.Repositories.Persistence;
using Hub.Repositories.RouteAssignments;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Hub.UnitTests.RouteAssignments;

public sealed class ManualRouteLinkCandidatesControllerTests
{
    [Fact]
    public async Task MissingBusinessSourceFailsClosedWithoutOpeningSql()
    {
        var options = new DbContextOptionsBuilder<HubDbContext>()
            .UseSqlServer("Server=127.0.0.1;Database=Unused;Integrated Security=true;TrustServerCertificate=true").Options;
        await using var db = new HubDbContext(options);
        var query = new SqlManualRouteLinkCandidatesQuery(db, [], null!, null!, new ManualRouteLinkCandidatePolicy(), null!);
        var result = await query.FindAsync(new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, 1, 20), default);
        Assert.Equal("authorization_unavailable", result.Code);
        Assert.Null(result.Page);
        Assert.Equal(System.Data.ConnectionState.Closed, db.Database.GetDbConnection().State);
    }
}
