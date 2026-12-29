using Hub.Models.Identity;

namespace Hub.Business.ActivityResults;

/// <summary>Identidad de sesión verificada en la solicitud HTTP autenticada.</summary>
public interface IResultSessionContext { Guid? SessionId { get; } }

/// <summary>Revalida y bloquea la sesión dentro de la transacción de la operación.</summary>
public interface IActivityResultSessionValidator
{
    Task<bool> IsValidAsync(Guid actorId, CancellationToken cancellationToken);
}

public static class ActivityResultSessionRules
{
    public static bool IsValid(UserSession? session, Guid actorId, DateTimeOffset now) =>
        actorId != Guid.Empty && session is not null && session.Id != Guid.Empty && session.UserId == actorId &&
        session.RevokedAtUtc is null && session.ExpiresAtUtc > now;
}