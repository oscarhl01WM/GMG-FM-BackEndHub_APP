using Hub.Business.ActivityResults;

namespace Hub.Api.ActivityResults;

/// <summary>Una instalación no habilita despachos sin configuración y verificación explícitas.</summary>
public sealed class EnvironmentActivitySendSafetyPolicy(IConfiguration configuration) : IActivitySendSafetyPolicy
{
    public bool Enabled => bool.TryParse(configuration["HubSpot:ActivitySend:Enabled"], out var value) && value;
    public bool HistoryVerified => bool.TryParse(configuration["HubSpot:ActivitySend:HistoryVerified"], out var value) && value;
}
