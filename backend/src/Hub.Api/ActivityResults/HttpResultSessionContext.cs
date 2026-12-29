using Hub.Business.ActivityResults;

namespace Hub.Api.ActivityResults;

/// <summary>Obtiene el identificador únicamente del principal autenticado.</summary>
public sealed class HttpResultSessionContext(IHttpContextAccessor accessor) : IResultSessionContext
{
    public Guid? SessionId => Guid.TryParse(accessor.HttpContext?.User.FindFirst("sid")?.Value, out var id) && id != Guid.Empty ? id : null;
}