using System.Security.Claims;
using Hub.Business.ActivityTracking;
using Hub.Business.Reports;
using Hub.Business.Students;
using Hub.Models.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Hub.Api.Controllers;

[ApiController]
[Authorize(Roles = nameof(UserRole.SuperAdmin) + "," + nameof(UserRole.Coordination))]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("api/v1/reports/student-activity-results")]
public sealed class StudentActivityResultsReportController(StudentActivityResultsReportService report) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType(typeof(StudentActivityResultsPage), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Get([FromQuery] StudentActivityResultsRequest request, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var actorId)) return Forbid();
        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "businessState", "period", "coordination", "route", "activity", "page", "pageSize" };
        if (Request.Query.Any(item => !allowed.Contains(item.Key) || item.Value.Count != 1))
            return BadRequest(new { message = "Revisa los parámetros solicitados." });
        try { return Ok(await report.ListAsync(actorId, request, cancellationToken)); }
        catch (StudentCachePendingException)
        {
            Response.Headers.RetryAfter = "2";
            return StatusCode(StatusCodes.Status202Accepted, new { status = "loading" });
        }
        catch (StudentCacheUnavailableException) { return Problem(statusCode: 503, title: "No fue posible consultar el reporte."); }
        catch (TrackingReferenceStaleException ex) { return Conflict(new { code = ex.Code }); }
        catch (ArgumentException) { return BadRequest(new { message = "Revisa los parámetros solicitados." }); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception) { return Problem(statusCode: 503, title: "No fue posible consultar el reporte."); }
    }
}
