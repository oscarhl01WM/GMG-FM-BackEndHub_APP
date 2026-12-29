using Hub.Business.Students;
using Hub.Models.Enums;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hub.Repositories.Students;

public sealed class StudentOwnerAccountResolver(HubDbContext db) : IStudentOwnerAccountResolver
{
    public async Task<Guid?> FindActiveUniqueByEmailAsync(string email, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(email) || email.Length > 320) return null;
        var normalized = email.Trim();
        var candidates = await db.Accounts.AsNoTracking().Where(account => account.Email == normalized &&
                account.Status == UserAccountStatus.Active && account.Role == UserRole.Coordination)
            .Take(2).ToListAsync(cancellationToken);
        var matches = candidates.Where(account => account.CanSignIn() &&
            string.Equals(account.Email.Trim(), normalized, StringComparison.OrdinalIgnoreCase)).ToArray();
        return matches.Length == 1 ? matches[0].Id : null;
    }
}
