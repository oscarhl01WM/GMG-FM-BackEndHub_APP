using System.Security.Cryptography;
using System.Text.Json;
using Hub.Business.ActivityTracking;
using Microsoft.AspNetCore.DataProtection;

namespace Hub.Api.ActivityTracking;

/// <summary>Emite referencias opacas y de corta duración asociadas a la cuenta solicitante.</summary>
public sealed class CoordinationReferenceService(IDataProtectionProvider provider) : ICoordinationReferenceService
{
    private readonly ITimeLimitedDataProtector protector = provider.CreateProtector("Hub.ActivityTracking.Coordination.v1").ToTimeLimitedDataProtector();
    private sealed record Reference(Guid ActorId, string OwnerId);

    public string Protect(Guid actorId, string ownerId)
    {
        if (actorId == Guid.Empty || string.IsNullOrWhiteSpace(ownerId)) throw new ArgumentException("Coordinación inválida.");
        return protector.Protect(JsonSerializer.Serialize(new Reference(actorId, ownerId)), TimeSpan.FromHours(1));
    }

    public string? Unprotect(Guid actorId, string token)
    {
        if (actorId == Guid.Empty || string.IsNullOrWhiteSpace(token)) return null;
        try
        {
            var reference = JsonSerializer.Deserialize<Reference>(protector.Unprotect(token));
            return reference?.ActorId == actorId && !string.IsNullOrWhiteSpace(reference.OwnerId) ? reference.OwnerId : null;
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or ArgumentException)
        { return null; }
    }
}
