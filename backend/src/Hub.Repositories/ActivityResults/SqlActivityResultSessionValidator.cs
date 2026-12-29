using Hub.Business.ActivityResults;
using Hub.Business.Identity;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hub.Repositories.ActivityResults;

/// <summary>Relee la sesión bajo bloqueo hasta finalizar la transacción.</summary>
public sealed class SqlActivityResultSessionValidator(HubDbContext db, IResultSessionContext context, IClock clock) : IActivityResultSessionValidator
{
    public async Task<bool> IsValidAsync(Guid actorId, CancellationToken cancellationToken)
    {
        if (!db.Database.IsSqlServer() || db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("La validación requiere una transacción SQL Server.");
        if (context.SessionId is not Guid sessionId || sessionId == Guid.Empty) return false;
        var session = await db.Sessions.FromSqlInterpolated(
            $"SELECT * FROM [USER_SESSION] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {sessionId}")
            .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        return ActivityResultSessionRules.IsValid(session, actorId, clock.UtcNow);
    }
}