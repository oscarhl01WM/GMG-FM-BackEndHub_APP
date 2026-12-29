using Hub.Repositories.Persistence;
using Hub.Repositories.RouteAssignments;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Hub.UnitTests.RouteAssignments;

public sealed class RouteAssignmentOperationQueryTests
{
    [Fact]
    public async Task MissingBusinessSourceFailsClosedWithoutOpeningSql()
    {
        var options = new DbContextOptionsBuilder<HubDbContext>()
            .UseSqlServer("Server=127.0.0.1;Database=Unused;Integrated Security=true;TrustServerCertificate=true").Options;
        await using var db = new HubDbContext(options);
        var query = new SqlRouteAssignmentOperationQuery(db, [], null!, null!, null!, null!);
        var result = await query.FindAsync(Guid.NewGuid(), Guid.NewGuid(), default);
        Assert.Equal("authorization_unavailable", result.Code);
        Assert.Null(result.Operation);
        Assert.Equal(System.Data.ConnectionState.Closed, db.Database.GetDbConnection().State);
    }
}
