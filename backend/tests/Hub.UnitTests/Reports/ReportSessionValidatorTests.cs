using Hub.Business.ActivityResults;
using Hub.Business.Identity;
using Hub.Models.Identity;
using Hub.Repositories.Persistence;
using Hub.Repositories.Reports;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Hub.UnitTests.Reports;

public sealed class ReportSessionValidatorTests
{
    [Fact]
    public async Task ReadsExistingSessionWithoutRequiringATransactionAndRejectsRevocation()
    {
        var options = new DbContextOptionsBuilder<HubDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new HubDbContext(options);
        var actor = Guid.NewGuid(); var sessionId = Guid.NewGuid(); var now = DateTimeOffset.UtcNow;
        db.Sessions.Add(new UserSession { Id = sessionId, UserId = actor, CreatedAtUtc = now.AddMinutes(-5), ExpiresAtUtc = now.AddHours(1) });
        await db.SaveChangesAsync();
        var validator = new ReportSessionValidator(db, new Context(sessionId), new Clock(now));
        Assert.True(await validator.IsValidAsync(actor, default));
        Assert.False(await validator.IsValidAsync(Guid.NewGuid(), default));
        var session = await db.Sessions.SingleAsync(item => item.Id == sessionId);
        session.RevokedAtUtc = now; await db.SaveChangesAsync();
        Assert.False(await validator.IsValidAsync(actor, default));
        Assert.Null(db.Database.CurrentTransaction);
    }
    [Fact]
    public async Task RejectsMissingOrExpiredSession()
    {
        var options = new DbContextOptionsBuilder<HubDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new HubDbContext(options);
        var actor = Guid.NewGuid(); var id = Guid.NewGuid(); var now = DateTimeOffset.UtcNow;
        db.Sessions.Add(new UserSession { Id = id, UserId = actor, CreatedAtUtc = now.AddHours(-2), ExpiresAtUtc = now.AddMinutes(-1) });
        await db.SaveChangesAsync();
        Assert.False(await new ReportSessionValidator(db, new Context(id), new Clock(now)).IsValidAsync(actor, default));
        Assert.False(await new ReportSessionValidator(db, new Context(null), new Clock(now)).IsValidAsync(actor, default));
    }
    private sealed class Context(Guid? id) : IResultSessionContext { public Guid? SessionId => id; }
    private sealed class Clock(DateTimeOffset now) : IClock { public DateTimeOffset UtcNow => now; }
}
