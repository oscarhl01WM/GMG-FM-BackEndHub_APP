using System.Security.Claims;
using System.Text.Json;
using Hub.Api.Reports;
using Hub.Business.ActivityTracking;
using Hub.Business.Reports;
using Hub.Business.Students;
using Hub.Models.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Hub.Api.Controllers;

public sealed record ReportExportRequest(IReadOnlyDictionary<string, JsonElement>? Filters,
    IReadOnlyList<string>? Columns, bool AcceptPartial = false);

[ApiController]
[Authorize(Roles = nameof(UserRole.SuperAdmin) + "," + nameof(UserRole.Coordination))]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("api/v1/reports/{report}/export")]
public sealed class ReportExportController(IReportExportService exporter) : ControllerBase
{
    private const string ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    private static readonly IReadOnlyDictionary<string, string> ReportFilenames = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["student-route-progress"] = "consulta-avance-de-ruta.xlsx",
        ["activity-tracking"] = "consulta-seguimiento-agregado.xlsx",
        ["student-activity-results"] = "consulta-resultados-por-estudiante-y-actividad.xlsx"
    };

    [HttpPost]
    [ProducesResponseType(typeof(FileContentResult), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Export(string report, [FromBody] ReportExportRequest? request, CancellationToken cancellationToken)
    {
        if (!ReportFilenames.TryGetValue(report, out var filename)) return NotFound();
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var actorId)) return Forbid();
        if (request?.Filters is null || request.Columns is null) return BadRequest(new { code = "invalid_export_request" });
        try
        {
            var bytes = await exporter.ExportAsync(actorId, report, request.Filters, request.Columns, request.AcceptPartial, cancellationToken);
            Response.Headers.CacheControl = "private, no-store";
            return File(bytes, ContentType, filename);
        }
        catch (StudentCachePendingException)
        {
            Response.Headers.RetryAfter = "2";
            return StatusCode(StatusCodes.Status202Accepted, new { status = "loading" });
        }
        catch (ReportExportPartialException) { return Conflict(new { code = "export_partial_confirmation_required" }); }
        catch (ReportExportEmptyException) { return Conflict(new { code = "export_empty" }); }
        catch (TrackingReferenceStaleException ex) { return Conflict(new { code = ex.Code }); }
        catch (ArgumentException) { return BadRequest(new { code = "invalid_export_request" }); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (ReportExportValueException) { return UnprocessableEntity(new { code = "export_value_not_representable" }); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception) { return Problem(statusCode: 503, title: "No fue posible generar el archivo."); }
    }
}
