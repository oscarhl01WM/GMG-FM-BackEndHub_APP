using Hub.Business.RouteAssignments;
using Hub.Models.Enums;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hub.Repositories.RouteAssignments;

/// <summary>Conserva cuentas y rangos de cobertura hasta finalizar la transacción existente.</summary>
internal static class SqlRouteAuthorizationLocks
{
    public static async Task<bool> AcquireAsync(HubDbContext db, Guid actorId,
        IReadOnlyCollection<AssignmentBusinessContext> businesses, CancellationToken token)
    {
        if (!db.Database.IsSqlServer() || db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Se requiere una transacción SQL Server.");
        var owners = businesses.Where(x => x.OwnerAccountId.HasValue).Select(x => x.OwnerAccountId!.Value)
            .Distinct().OrderBy(x => x).ToArray();
        var actorExists = false;
        foreach (var id in owners.Append(actorId).Distinct().OrderBy(x => x))
        {
            var account = await db.Accounts.FromSqlInterpolated(
                $"SELECT * FROM [APP_USER] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {id}")
                .AsNoTracking().SingleOrDefaultAsync(token);
            if (id == actorId) actorExists = account is not null;
        }
        foreach (var ownerId in owners.Where(x => x != actorId))
        {
            _ = await db.Coverages.FromSqlInterpolated($"""
                SELECT * FROM [COVERAGE] WITH (UPDLOCK, HOLDLOCK)
                WHERE [DelegateAccountId] = {actorId} AND [CoveredAccountId] = {ownerId}
                """).AsNoTracking().ToListAsync(token);
        }
        return actorExists;
    }

    public static async Task<IReadOnlyList<AssignmentBusinessContext>> RevalidateOwnersAsync(HubDbContext db,
        IReadOnlyList<AssignmentBusinessContext> businesses, CancellationToken token)
    {
        if (!businesses.Any(x => x.OwnerAccountId.HasValue)) return businesses;
        // La identidad de cartera se comprueba dentro de la transacción, incluidos correos reutilizados.
        // HOLDLOCK conserva los rangos hasta el commit; se proyectan solo los datos mínimos necesarios.
        var accounts = await db.Accounts.FromSqlRaw("SELECT * FROM [APP_USER] WITH (HOLDLOCK)")
            .AsNoTracking().Select(x => new { x.Id, x.Email, x.Role }).ToArrayAsync(token);
        return businesses.Select(business =>
        {
            if (!business.OwnerAccountId.HasValue || string.IsNullOrWhiteSpace(business.VerifiedOwnerEmail))
                return business with { OwnerAccountId = null };
            var matches = accounts.Where(x => string.Equals(x.Email, business.VerifiedOwnerEmail, StringComparison.OrdinalIgnoreCase))
                .Take(2).ToArray();
            return matches.Length == 1 && matches[0].Id == business.OwnerAccountId && matches[0].Role == UserRole.Coordination
                ? business : business with { OwnerAccountId = null };
        }).ToArray();
    }
}
