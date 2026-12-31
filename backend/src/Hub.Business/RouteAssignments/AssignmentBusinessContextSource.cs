using System.Security.Cryptography;
using System.Text.Json;
using Hub.Business.Authorization;
using Hub.Business.Students;
using Hub.Models.Students;

namespace Hub.Business.RouteAssignments;

/// <summary>Obtiene el estado vigente y resuelve la coordinación local sin inferirla por nombre.</summary>
/// <remarks>Usa la última proyección disponible; los cambios en CRM se conocen tras el refresco de la caché.</remarks>
public sealed class AssignmentBusinessContextSource(
    IStudentDirectoryRepository students,
    StudentCacheService cache,
    IAssignmentOwnerLookup owners,
    BusinessAuthorizationService authorization) : IAssignmentBusinessContextSource
{
    public async Task<AssignmentBusinessContext?> FindCurrentAsync(Guid actorId, Guid studentId, CancellationToken cancellationToken)
    {
        if (actorId == Guid.Empty || studentId == Guid.Empty) throw new ArgumentException("Actor o negocio inválido.");
        var permission = await authorization.AuthorizeAsync(new BusinessAuthorizationContext(actorId,
            ProtectedBusinessAction.Read, studentId, BusinessLifecycleState.Unknown, null, null, "Student"), cancellationToken);
        if (!permission.Allowed) return null;

        var student = await students.FindAsync(studentId, cancellationToken);
        if (student is null || student.Id != studentId || string.IsNullOrWhiteSpace(student.HubspotDealId) ||
            string.IsNullOrWhiteSpace(student.HubspotContactId)) return null;
        var cached = await cache.ReadAsync([studentId], cancellationToken, StudentCacheReadScope.Authorization);
        if (cached.Pending || cached.Unavailable || !cached.Profiles.TryGetValue(studentId, out var profile) ||
            !student.MatchesCache(profile) || profile.DealState != StudentCacheComponentState.Available) return null;
        var rawState = profile.State;
        var state = rawState switch
        {
            "Activo" => BusinessLifecycleState.Active,
            "Egresado" => BusinessLifecycleState.Graduated,
            "Excluido" => BusinessLifecycleState.Excluded,
            "Retiro voluntario" => BusinessLifecycleState.VoluntaryWithdrawal,
            _ => BusinessLifecycleState.Unknown
        };

        Guid? localOwner = null;
        string? ownerId = null;
        string? ownerEmail = null;
        bool? ownerActive = null;
        var ownerSourceAvailable = false;
        var ownerLookupUnavailable = false;
        if (state == BusinessLifecycleState.Active)
        {
            ownerId = profile.CoordinatorId;
            ownerSourceAvailable = true;
            if (!string.IsNullOrWhiteSpace(ownerId))
            {
                if (cached.Owners.TryGetValue(ownerId, out var owner) && owner.FetchedAtUtc is not null &&
                    owner.State is StudentCacheComponentState.Available or StudentCacheComponentState.Excluded)
                {
                    ownerEmail = owner.Email;
                    ownerActive = owner.Active;
                }
                else { ownerSourceAvailable = false; ownerLookupUnavailable = true; }
                if (ownerActive is null || (ownerActive == true && string.IsNullOrWhiteSpace(ownerEmail)))
                    ownerLookupUnavailable = true;
                if (ownerActive == true && !string.IsNullOrWhiteSpace(ownerId) && !string.IsNullOrWhiteSpace(ownerEmail))
                {
                    try
                    {
                        localOwner = await owners.FindUnambiguousCoordinationAsync(ownerEmail, cancellationToken);
                        if (localOwner == Guid.Empty) localOwner = null;
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                    catch (Exception) { ownerLookupUnavailable = true; }
                }
            }
        }

        // La revisión identifica los valores observados sin guardar los datos de perfil en la operación.
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            student.Id, student.HubspotDealId, student.HubspotContactId, student.AssociationGeneration, State = rawState,
            ownerSourceAvailable, ownerLookupUnavailable, ownerId, ownerEmail, ownerActive, localOwner,
            cached.OldestAffectedAtUtc
        });
        return new AssignmentBusinessContext(student.Id, state, localOwner, Convert.ToBase64String(SHA256.HashData(bytes)),
            localOwner.HasValue ? ownerEmail : null, ownerLookupUnavailable, cached.OldestAffectedAtUtc)
        {
            // Se llega aquí solo con identidad y componente de negocio disponibles en una lectura cacheada confirmada.
            IsolatedStateDataFailure = state == BusinessLifecycleState.Unknown
        };
    }
}
