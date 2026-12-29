using Hub.Business.Identity;
using Hub.Models.Enums;

namespace Hub.Business.Students;

public sealed class StudentCacheBusyException : Exception;

/// <summary>Lectura explícita de origen, limitada y coordinada con el refresco compartido.</summary>
public sealed class StudentDirectProfileReadService(
    IUserAccountRepository accounts, IStudentDirectoryRepository students, IStudentCacheRepository repository,
    StudentCacheRefreshEngine engine, IStudentDirectoryService directory, StudentCrmRateLimiter limiter, TimeSpan leaseDuration, TimeSpan timeout)
{
    public async Task<StudentProfileItem?> ReadAsync(Guid actorId, Guid studentId, CancellationToken cancellationToken)
    {
        var actor = await accounts.FindByIdAsync(actorId, cancellationToken);
        if (actor is null || !actor.CanSignIn() || actor.MustChangePassword || actor.Role != UserRole.SuperAdmin) throw new UnauthorizedAccessException();
        var target = await students.FindAsync(studentId, cancellationToken);
        if (target is null) return null;
        if (timeout <= TimeSpan.Zero || timeout >= leaseDuration) throw new InvalidOperationException("Configuración de lectura directa inválida.");
        var holder = Guid.NewGuid();
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        operation.CancelAfter(timeout);
        var lease = await repository.AcquireLeaseAsync(holder, leaseDuration, operation.Token);
        if (lease is null) throw new StudentCacheBusyException();
        try
        {
            var refreshed = await engine.RefreshAsync([target], lease, operation.Token, forceDirect: true);
            if (refreshed.Succeeded != 1 || refreshed.Failed != 0) throw new StudentCacheUnavailableException();
            var current = await students.FindAsync(studentId, operation.Token);
            if (current is null || current.AssociationGeneration != target.AssociationGeneration ||
                !string.Equals(current.HubspotDealId, target.HubspotDealId, StringComparison.Ordinal) ||
                !string.Equals(current.HubspotContactId, target.HubspotContactId, StringComparison.Ordinal))
                throw new StudentCacheUnavailableException();
            return await directory.GetAsync(actorId, studentId, operation.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { throw new StudentCacheUnavailableException(); }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try { await limiter.WaitForSpacingAsync(cleanup.Token); await repository.ReleaseLeaseAsync(holder, lease.Generation, cleanup.Token); }
            catch (Exception) { /* El lease caduca si la liberación no puede completarse. */ }
        }
    }
}
