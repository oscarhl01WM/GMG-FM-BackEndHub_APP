using Hub.Business.ActivityResults;
using Hub.Business.DirectActivityAssignments;
using Hub.Business.Identity;
using Hub.Models.Identity;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hub.Repositories.DirectActivityAssignments;

/// <summary>La cuenta y coberturas deben estar protegidas antes de leer la sesión.</summary>
public sealed class DirectActivityAssignmentSessionValidator(HubDbContext db, IDirectActivityAssignmentSessionContext context, IClock clock)
    : IDirectActivityAssignmentSessionValidator
{
    public async Task<bool> IsValidAsync(Guid actorId, CancellationToken token)
    {
        if (!db.Database.IsSqlServer() || db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Se requiere una transacción SQL Server.");
        if (context.SessionId is not Guid id || id == Guid.Empty) return false;
        var session = await db.Sessions.FromSqlInterpolated($"SELECT * FROM [USER_SESSION] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {id}")
            .AsNoTracking().SingleOrDefaultAsync(token);
        return IsValid(session, actorId, clock.UtcNow);
    }
    public static bool IsValid(UserSession? session, Guid actorId, DateTimeOffset now) => ActivityResultSessionRules.IsValid(session, actorId, now);
}
