using System.Security.Claims;
using Hub.Business.ActivityTracking;
using Hub.Business.Students;
using Hub.Models.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Hub.Api.Controllers;

[ApiController]
[Authorize(Roles = nameof(UserRole.SuperAdmin) + "," + nameof(UserRole.Coordination))]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("api/v1/activity-tracking")]
public sealed class ActivityTrackingController(ActivityTrackingService tracking) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] ActivityTrackingRequest request, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var actorId) ||
            !Enum.TryParse<UserRole>(User.FindFirstValue(ClaimTypes.Role), out var role) || !Enum.IsDefined(role)) return Forbid();
        try { return Ok(await tracking.ListAsync(actorId, role, request, cancellationToken)); }
        catch (StudentCachePendingException)
        {
            Response.Headers.RetryAfter = "2";
            return StatusCode(StatusCodes.Status202Accepted, new { status = "loading" });
        }
        catch (StudentCacheUnavailableException) { return Problem(statusCode: 503, title: "No fue posible consultar el seguimiento."); }
        catch (TrackingReferenceStaleException ex) { return Conflict(new { code = ex.Code }); }
        catch (ArgumentException) { return BadRequest(new { message = "Revisa los filtros solicitados." }); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception) { return Problem(statusCode: 503, title: "No fue posible consultar el seguimiento."); }
    }
}
