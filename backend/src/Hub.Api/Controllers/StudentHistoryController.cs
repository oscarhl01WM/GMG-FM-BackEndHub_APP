using System.Security.Claims;
using Hub.Business.ActivityResults;
using Hub.Models.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Hub.Api.Controllers;

[ApiController]
[Authorize(Roles = nameof(UserRole.SuperAdmin) + "," + nameof(UserRole.Coordination))]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("api/v1/students/{studentId:guid}/history")]
public sealed class StudentHistoryController(StudentHistoryService history) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(Guid studentId, [FromQuery] string? kind, [FromQuery] string? activity,
        [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, [FromQuery] string? actor,
        [FromQuery] int offset = 0, [FromQuery] int limit = 20, CancellationToken cancellationToken = default)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var actorId) || actorId == Guid.Empty) return Unauthorized();
        try
        {
            var result = await history.FindAsync(actorId, studentId, new(kind, activity, from, to, actor, offset, limit), cancellationToken);
            return result.Code switch
            {
                "ok" when result.Page is not null => Ok(result.Page),
                "session_invalid" => Unauthorized(),
                "invalid_input" => BadRequest(new { code = result.Code, message = "Revisa los filtros del historial." }),
                "permission_denied" => StatusCode(403, new { code = result.Code, message = "No tiene permiso para consultar el historial." }),
                _ => Unavailable()
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception) { return Unavailable(); }
    }

    private ObjectResult Unavailable() => StatusCode(StatusCodes.Status503ServiceUnavailable,
        new { code = "history_unavailable", message = "No fue posible consultar el historial. Inténtalo más tarde." });
}
