using Hub.Business.ActivityResults;
using Hub.Business.Identity;
using Hub.Business.Reports;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hub.Repositories.Reports;

/// <summary>Relee la sesión autenticada con una lectura ordinaria y sin transacción prolongada.</summary>
public sealed class ReportSessionValidator(HubDbContext db, IResultSessionContext context, IClock clock) : IReportSessionValidator
{
    public async Task<bool> IsValidAsync(Guid actorId, CancellationToken cancellationToken)
    {
        if (context.SessionId is not Guid sessionId || sessionId == Guid.Empty) return false;
        var session = await db.Sessions.AsNoTracking().SingleOrDefaultAsync(item => item.Id == sessionId, cancellationToken);
        return ActivityResultSessionRules.IsValid(session, actorId, clock.UtcNow);
    }
}
