using System.Data;
using Hub.Business.RouteAssignments;
using Hub.Repositories.Persistence;
using Hub.Repositories.RouteAssignments;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Hub.UnitTests.RouteAssignments;

public sealed class RouteVersionLockTests
{
    [Fact]
    public async Task RejectsLockWithoutTransactionBeforeOpeningTheConnection()
    {
        var options = new DbContextOptionsBuilder<HubDbContext>()
            .UseSqlServer("Server=127.0.0.1;Database=Unused;Integrated Security=true;TrustServerCertificate=true")
            .Options;
        await using var db = new HubDbContext(options);
        var error = await Assert.ThrowsAsync<RouteVersionLockException>(() =>
            new SqlRouteVersionLock(db).AcquireAsync(Guid.NewGuid(), CancellationToken.None));
        Assert.Equal("transaction_required", error.Code);
        Assert.Equal(ConnectionState.Closed, db.Database.GetDbConnection().State);
    }

    [Fact]
    public async Task RejectsInvalidIdentityAndUnsupportedProvider()
    {
        var options = new DbContextOptionsBuilder<HubDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new HubDbContext(options);
        var service = new SqlRouteVersionLock(db);
        Assert.Equal("invalid_input", (await Assert.ThrowsAsync<RouteVersionLockException>(() =>
            service.AcquireAsync(Guid.Empty, CancellationToken.None))).Code);
        Assert.Equal("provider_unsupported", (await Assert.ThrowsAsync<RouteVersionLockException>(() =>
            service.AcquireAsync(Guid.NewGuid(), CancellationToken.None))).Code);
    }
}
