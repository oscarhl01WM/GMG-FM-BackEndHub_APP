using System.Security.Claims;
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
        CancellationToken cancellationToken = default)
    {
        if (!TryActor(out var actorId) || !TryRole(out var role)) return Forbid();
        var authenticatedEmail = HttpContext.Items["AuthenticatedEmail"] as string;
        try { return Ok(await students.ListAsync(actorId, role, state, page, filters, coordination, authenticatedEmail, cancellationToken)); }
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
}
