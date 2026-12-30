using System.Security.Claims;
using Hub.Business.Reports;
using Hub.Business.Students;
using Hub.Models.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Hub.Api.Controllers;

public sealed class ActivityTrackingReportOptions { public bool Enabled { get; set; } }

[ApiController]
[Authorize(Roles = nameof(UserRole.SuperAdmin) + "," + nameof(UserRole.Coordination))]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("api/v1/reports/activity-tracking")]
public sealed class ActivityTrackingReportController(ActivityTrackingReportService report,
    IOptions<ActivityTrackingReportOptions> options) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get([FromQuery] int page = 1, [FromQuery] int pageSize = 25,
        CancellationToken cancellationToken = default, [FromQuery] string? period = null, [FromQuery] Guid? routeId = null,
        [FromQuery] bool withoutRoute = false, [FromQuery] Guid? activityTypeId = null, [FromQuery] string? coordinatorId = null)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var actorId)) return Forbid();
        if (!options.Value.Enabled) return Problem(statusCode: 503, title: "La consulta aún no está disponible.");
        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "page", "pageSize", "period", "routeId", "withoutRoute", "activityTypeId", "coordinatorId" };
        if (Request.Query.Any(item => !allowed.Contains(item.Key) || item.Value.Count != 1))
            return BadRequest(new { message = "Revisa los parámetros solicitados." });
        try { return Ok(await report.ListAsync(actorId, new(Period: period, RouteId: routeId, WithoutRoute: withoutRoute, ActivityTypeId: activityTypeId, CoordinatorId: coordinatorId, Page: page, PageSize: pageSize), cancellationToken)); }
        catch (StudentCachePendingException)
        {
            Response.Headers.RetryAfter = "2";
            return StatusCode(StatusCodes.Status202Accepted, new { status = "loading" });
        }
        catch (StudentCacheUnavailableException) { return Problem(statusCode: 503, title: "No fue posible consultar el reporte."); }
        catch (ArgumentException) { return BadRequest(new { message = "Revisa los parámetros solicitados." }); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception) { return Problem(statusCode: 503, title: "No fue posible consultar el reporte."); }
    }
}
