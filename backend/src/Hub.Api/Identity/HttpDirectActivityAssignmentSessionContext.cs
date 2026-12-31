using Hub.Business.DirectActivityAssignments;
using Hub.Repositories.DirectActivityAssignments;

namespace Hub.Api.Identity;

/// <summary>Solo el principal autenticado aporta el sid; no se acepta desde el cuerpo de la confirmación.</summary>
public sealed class HttpDirectActivityAssignmentSessionContext(IHttpContextAccessor accessor) : IDirectActivityAssignmentSessionContext
{
    public Guid? SessionId => Guid.TryParse(accessor.HttpContext?.User.FindFirst("sid")?.Value, out var id) && id != Guid.Empty ? id : null;
}

/// <summary>Cada negocio usa un scope nuevo, incluso dentro del grupo; no comparte tracking ni transacción.</summary>
public sealed class ScopedDirectActivityAssignmentWriter(IServiceScopeFactory scopes) : IDirectActivityAssignmentWriter
{
    public async Task<DirectConfirmationResult> ConfirmAsync(Guid actorId, Guid studentId, DirectSingleConfirmationInput input, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<DirectActivityAssignmentWriter>().ConfirmAsync(actorId, studentId, input, token);
    }
}
