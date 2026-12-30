using System.Security.Claims;
using System.Globalization;
using System.Text.RegularExpressions;
using Hub.Business.Students;
using Hub.Models.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Hub.Api.Controllers;

[ApiController]
[Authorize(Roles = nameof(UserRole.SuperAdmin) + "," + nameof(UserRole.Coordination))]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("api/v1/students")]
public sealed class StudentsController(IStudentDirectoryService students, StudentDirectProfileReadService? directRead = null,
    ILogger<StudentsController>? logger = null) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string state = "Activo", [FromQuery] int page = 1,
        [FromQuery(Name = "filters")] Dictionary<string, string>? filters = null,
        [FromQuery] string? coordination = null,
        [FromQuery] string? progressMin = null, [FromQuery] string? progressMax = null,
        CancellationToken cancellationToken = default)
    {
        if (!TryActor(out var actorId) || !TryRole(out var role)) return Forbid();
        var authenticatedEmail = HttpContext.Items["AuthenticatedEmail"] as string;
        try
        {
            if (Request.Query["progressMin"].Count > 1 || Request.Query["progressMax"].Count > 1 ||
                !TryProgress(progressMin, out var minimum) || !TryProgress(progressMax, out var maximum) ||
                (minimum.HasValue && maximum.HasValue && minimum > maximum))
                return BadRequest(new { message = "Revisa el estado, la página y los filtros solicitados." });
            var range = minimum.HasValue || maximum.HasValue ? new StudentProgressRange(minimum, maximum) : null;
            return Ok(await students.ListAsync(actorId, role, state, page, filters, coordination, authenticatedEmail, range, cancellationToken));
        }
        catch (StudentCachePendingException)
        {
            Response.Headers.RetryAfter = "2";
            return StatusCode(StatusCodes.Status202Accepted, new { status = "loading" });
        }
        catch (StudentCacheUnavailableException) { return Problem(statusCode: 503, title: "No fue posible consultar los estudiantes."); }
        catch (ArgumentException) { return BadRequest(new { message = "Revisa el estado, la página y los filtros solicitados." }); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception) { return Problem(statusCode: 503, title: "No fue posible consultar los estudiantes."); }
    }

    [HttpGet("{id:guid}/profile")]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken)
    {
        if (!TryActor(out var actorId)) return Forbid();
        try
        {
            var student = await students.GetAsync(actorId, id, cancellationToken);
            return student is null ? NotFound() : Ok(student);
        }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception) { return Problem(statusCode: 503, title: "No fue posible consultar el estudiante."); }
    }

    [HttpPost("{id:guid}/direct-profile-reads")]
    [Authorize(Roles = nameof(UserRole.SuperAdmin))]
    public async Task<IActionResult> ReadDirectly(Guid id, CancellationToken cancellationToken)
    {
        if (!TryActor(out var actorId)) { LogDirect("denegada"); return Forbid(); }
        if (directRead is null) { LogDirect("indisponible"); return Problem(statusCode: 503, title: "No fue posible consultar el estudiante."); }
        try
        {
            var student = await directRead.ReadAsync(actorId, id, cancellationToken);
            LogDirect(student is null ? "no_encontrado" : "exitosa");
            return student is null ? NotFound() : Ok(student);
        }
        catch (UnauthorizedAccessException) { LogDirect("denegada"); return Forbid(); }
        catch (StudentCacheBusyException)
        {
            LogDirect("ocupada");
            Response.Headers.RetryAfter = "5";
            return StatusCode(StatusCodes.Status429TooManyRequests, new { message = "La consulta está ocupada. Inténtalo de nuevo." });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { LogDirect("cancelada"); throw; }
        catch (Exception) { LogDirect("indisponible"); return Problem(statusCode: 503, title: "No fue posible consultar el estudiante."); }
    }

    private void LogDirect(string outcome) => logger?.LogInformation("Lectura directa de perfil: {Outcome}.", outcome);

    private bool TryActor(out Guid actorId) => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out actorId);

    private bool TryRole(out UserRole role) => Enum.TryParse(User.FindFirstValue(ClaimTypes.Role), out role)
        && Enum.IsDefined(role);

    private static bool TryProgress(string? value, out decimal? result)
    {
        result = null;
        if (value is null) return true;
        if (!Regex.IsMatch(value, @"^[0-9]{1,3}(\.[0-9]{1,2})?$", RegexOptions.CultureInvariant) ||
            !decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed) ||
            parsed is < 0 or > 100) return false;
        result = parsed;
        return true;
    }
}
