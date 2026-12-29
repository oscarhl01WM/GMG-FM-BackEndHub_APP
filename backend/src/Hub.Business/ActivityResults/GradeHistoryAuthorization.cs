using Hub.Business.Authorization;
using Hub.Business.Coverages;
using Hub.Business.Identity;
using Hub.Business.RouteAssignments;
using Hub.Models.Enums;

namespace Hub.Business.ActivityResults;

/// <summary>Autoriza historial solo por administración, cartera propia o cobertura vigente.</summary>
public sealed class GradeHistoryAuthorization(IUserAccountRepository accounts,
    ICoverageAuthorizationReader coverageReader, IClock clock)
{
    /// <summary>Reconsulta cuenta y cobertura; la consulta debe coordinar sus bloqueos con la lectura.</summary>
    public async Task<bool> CanReadAsync(Guid actorId, AssignmentBusinessContext business, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(business);
        if (actorId == Guid.Empty || business.StudentId == Guid.Empty || string.IsNullOrWhiteSpace(business.Revision) ||
            (business.State == BusinessLifecycleState.Unknown || !Enum.IsDefined(business.State))) return false;
        var actor = await accounts.FindByIdAsync(actorId, cancellationToken);
        if (actor is null || !actor.CanSignIn() || actor.MustChangePassword) return false;
        if (actor.Role == UserRole.SuperAdmin) return true;
        if (actor.Role != UserRole.Coordination || business.OwnerAccountId is not Guid ownerId || ownerId == Guid.Empty || business.OwnerLookupUnavailable)
            return false;
        if (ownerId == actor.Id) return true;
        var owner = await accounts.FindByIdAsync(ownerId, cancellationToken);
        if (owner is null || owner.Role != UserRole.Coordination) return false;
        DateOnly today;
        try { today = new LocalDateProvider(clock).Today(); }
        catch (TimeZoneNotFoundException) { return false; }
        catch (InvalidTimeZoneException) { return false; }
        return await coverageReader.FindActiveCoverageAsync(actor.Id, owner.Id, today, cancellationToken) is not null;
    }
}