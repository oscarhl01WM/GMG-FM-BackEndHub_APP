using Hub.Business.Identity;
using Hub.Models.Enums;
using Hub.Models.Identity;
using Hub.Repositories.Identity;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Hub.UnitTests.RouteAssignments;

public sealed class TransactionalSecurityEventWriterTests
{
    [Fact]
    public async Task RefusesToStageWithoutAnExplicitTransaction()
    {
        var options = new DbContextOptionsBuilder<HubDbContext>()
            .UseSqlServer("Server=127.0.0.1;Database=Unused;Integrated Security=true;TrustServerCertificate=true").Options;
        await using var db = new HubDbContext(options);
        ITransactionalSecurityEventWriter writer = new TransactionalSecurityEventWriter(db);
        var error = Assert.Throws<InvalidOperationException>(() => writer.Stage(Event()));
        Assert.Contains("transacción", error.Message);
        Assert.Empty(db.ChangeTracker.Entries<SecurityEvent>());
    }

    [Fact]
    public async Task RefusesNullEventWithoutTrackingChanges()
    {
        var options = new DbContextOptionsBuilder<HubDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new HubDbContext(options);
        var writer = new TransactionalSecurityEventWriter(db);
        Assert.Throws<ArgumentNullException>(() => writer.Stage(null!));
        Assert.Empty(db.ChangeTracker.Entries<SecurityEvent>());
    }

    private static SecurityEvent Event() => new(Guid.NewGuid(), SecurityEventAction.BusinessMutationDecision,
        SecurityEventOutcome.Succeeded, DateTimeOffset.UtcNow)
    { TargetType = "Student", TargetId = Guid.NewGuid().ToString("D"), AuthorizationBasis = AuthorizationBasis.SuperAdmin };
}
