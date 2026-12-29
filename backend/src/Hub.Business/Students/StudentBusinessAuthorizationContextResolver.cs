using Hub.Business.Authorization;
using Hub.Models.Students;

namespace Hub.Business.Students;

public interface IStudentOwnerAccountResolver
{
    Task<Guid?> FindActiveUniqueByEmailAsync(string email, CancellationToken cancellationToken);
}

public sealed record StudentMutationAuthorization(AuthorizationDecision Decision, StudentDataStatus DataStatus);

/// <summary>Forma un contexto de mutación desde caché y delega las reglas vigentes de autorización.</summary>
public sealed class StudentBusinessAuthorizationContextResolver(
    IStudentDirectoryRepository students, StudentCacheService cache, IStudentOwnerAccountResolver accounts,
    BusinessAuthorizationService authorization, TimeProvider clock)
{
    public async Task<StudentMutationAuthorization> AuthorizeMutationAsync(Guid actorId, Guid studentId, CancellationToken cancellationToken)
    {
        var identity = await students.FindAsync(studentId, cancellationToken);
        var state = BusinessLifecycleState.Unknown;
        Guid? ownerAccountId = null;
        DateTimeOffset? oldest = null;
        if (identity is not null)
        {
            var result = await cache.ReadAsync([studentId], cancellationToken, StudentCacheReadScope.Authorization);
            if (!result.Pending && !result.Unavailable && result.Profiles.TryGetValue(studentId, out var profile) &&
                profile.DealState == StudentCacheComponentState.Available)
            {
                var usedData = new List<StudentCacheDatum>
                {
                    new(profile.DealFetchedAtUtc, profile.DealLastFailureAtUtc, profile.DealFailureCategory)
                };
                state = profile.State switch
                {
                    "Activo" => BusinessLifecycleState.Active,
                    "Egresado" => BusinessLifecycleState.Graduated,
                    "Excluido" => BusinessLifecycleState.Excluded,
                    "Retiro voluntario" => BusinessLifecycleState.VoluntaryWithdrawal,
                    _ => BusinessLifecycleState.Unknown
                };
                if (!string.IsNullOrWhiteSpace(profile.CoordinatorId) && result.Owners.TryGetValue(profile.CoordinatorId, out var owner))
                {
                    usedData.Add(new(owner.FetchedAtUtc, owner.LastFailureAtUtc, owner.FailureCategory));
                    if (owner.State == StudentCacheComponentState.Available && owner.Active == true && !string.IsNullOrWhiteSpace(owner.Email))
                        ownerAccountId = await accounts.FindActiveUniqueByEmailAsync(owner.Email.Trim(), cancellationToken);
                }
                oldest = StudentCacheFreshness.OldestAffected(usedData, clock.GetUtcNow());
            }
        }
        var decision = await authorization.AuthorizeAsync(new BusinessAuthorizationContext(actorId, ProtectedBusinessAction.Mutate,
            studentId, state, ownerAccountId, null, "Student"), cancellationToken);
        return new(decision, new(false, oldest is not null, oldest));
    }
}
