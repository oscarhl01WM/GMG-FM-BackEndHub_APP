using System.Security.Cryptography;
using System.Text.Json;
using Hub.Business.Authorization;
using Hub.Business.Students;

namespace Hub.Business.RouteAssignments;

/// <summary>Obtiene el estado vigente y resuelve la coordinación local sin inferirla por nombre.</summary>
/// <remarks>Las lecturas CRM son externas a SQL; sus cambios posteriores no quedan bloqueados por la transacción local.</remarks>
public sealed class AssignmentBusinessContextSource(
    IStudentDirectoryRepository students,
    IStudentStateReader states,
    IStudentProfileReader profiles,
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
        var rawState = await states.ReadStateAsync(student.HubspotDealId, cancellationToken);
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
            StudentProfile? profile = null;
            try
            {
                profile = await profiles.ReadDirectoryAsync(student.HubspotDealId, student.HubspotContactId, cancellationToken);
                ownerSourceAvailable = profile is not null;
                if (profile is null) ownerLookupUnavailable = true;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception) { ownerLookupUnavailable = true; }
            if (profile is not null)
            {
                ownerId = profile.CoordinatorId;
                ownerEmail = profile.CoordinatorEmail;
                ownerActive = profile.CoordinatorActive;
                if (!string.IsNullOrWhiteSpace(ownerId) && (ownerActive is null ||
                    (ownerActive == true && string.IsNullOrWhiteSpace(ownerEmail))))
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
            student.Id, student.HubspotDealId, student.HubspotContactId, State = rawState,
            ownerSourceAvailable, ownerLookupUnavailable, ownerId, ownerEmail, ownerActive, localOwner
        });
        return new AssignmentBusinessContext(student.Id, state, localOwner, Convert.ToBase64String(SHA256.HashData(bytes)),
            localOwner.HasValue ? ownerEmail : null, ownerLookupUnavailable);
    }
}
