using Hub.Business.RouteAssignments;
using Hub.Models.Enums;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hub.Repositories.RouteAssignments;

/// <summary>Busca únicamente la identidad y el rol necesarios para resolver la cartera.</summary>
public sealed class AssignmentOwnerLookup(HubDbContext db) : IAssignmentOwnerLookup
{
    public async Task<Guid?> FindUnambiguousCoordinationAsync(string email, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(email)) return null;
        // SQL puede ignorar espacios finales: comparar literalmente sin normalizar y detectar reutilización.
        var candidates = await db.Accounts.AsNoTracking().Select(x => new { x.Id, x.Role, x.Email }).ToArrayAsync(cancellationToken);
        var matches = candidates.Where(x => string.Equals(x.Email, email, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        return matches.Length == 1 && matches[0].Role == UserRole.Coordination && matches[0].Id != Guid.Empty
            ? matches[0].Id : null;
    }
}
