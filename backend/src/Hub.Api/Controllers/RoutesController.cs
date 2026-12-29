using System.Security.Claims;
using Hub.Business.Routes;
using Hub.Models.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Hub.Api.Controllers;

[ApiController]
[Authorize(Roles = nameof(UserRole.SuperAdmin) + "," + nameof(UserRole.Coordination))]
[Route("api/v1/routes")]
public sealed class RoutesController(IRouteStore store, CreateRouteService create, RouteQueryService query,
    RouteStatusService status, CopyRouteVersionService copy) : ControllerBase
{
    [HttpGet("options/activity-types")]
    public async Task<IActionResult> Types(CancellationToken token)
    {
        try { return Ok(await store.GetTypesAsync(token)); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { return Unavailable(); }
    }

    [HttpGet("options/activities")]
    public async Task<IActionResult> Activities(CancellationToken token)
    {
        try { return Ok(await store.GetActivitiesAsync(token)); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { return Unavailable(); }
    }

    [HttpGet("versions")]
    public async Task<IActionResult> List([FromQuery] bool includeInactive, CancellationToken token)
    {
        try { return Ok(await query.ListAsync(includeInactive, token)); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { return Unavailable(); }
    }

    [HttpGet("versions/{versionId:guid}")]
    public async Task<IActionResult> Find(Guid versionId, CancellationToken token)
    {
        try { var item = await query.FindAsync(versionId, token); return item is null ? NotFound(new { code = "not_found", message = "No se encontró la versión." }) : Ok(item); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { return Unavailable(); }
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] RouteWriteInput? input, CancellationToken token)
    {
        if (!TryActor(out var actor)) return Unauthorized();
        try { return Result(await create.CreateAsync(actor, input, token)); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { return Unavailable(); }
    }

    [HttpGet("versions/{versionId:guid}/copy-preview")]
    public async Task<IActionResult> Preview(Guid versionId, CancellationToken token)
    {
        try { var item = await copy.PreviewAsync(versionId, token); return item is null ? NotFound(new { code = "not_found", message = "No se encontró la versión." }) : Ok(item); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { return Unavailable(); }
    }

    [HttpPost("versions/{versionId:guid}/copies")]
    public async Task<IActionResult> Copy(Guid versionId, [FromBody] RouteCopyInput? input, CancellationToken token)
    {
        if (!TryActor(out var actor)) return Unauthorized();
        try { return Result(await copy.CopyAsync(actor, versionId, input, token), true); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { return Unavailable(); }
    }

    [HttpPut("versions/{versionId:guid}/status")]
    [Authorize(Roles = nameof(UserRole.SuperAdmin))]
    public async Task<IActionResult> Status(Guid versionId, [FromBody] RouteStatusInput? input, CancellationToken token)
    {
        if (!TryActor(out _)) return Unauthorized();
        try { return Result(await status.SetStatusAsync(versionId, input, token)); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { return Unavailable(); }
    }

    [HttpPut("versions/{versionId:guid}")]
    public IActionResult DeferredEdit(Guid versionId)
    {
        if (!TryActor(out _)) return Unauthorized();
        if (!User.IsInRole(nameof(UserRole.SuperAdmin)) && !User.IsInRole(nameof(UserRole.Coordination))) return Forbid();
        return StatusCode(StatusCodes.Status503ServiceUnavailable,
            new { code = "editing_unavailable", message = "La edición de versiones aún no está disponible." });
    }

    private bool TryActor(out Guid actorId) => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out actorId) && actorId != Guid.Empty;

    private IActionResult Result(RouteWriteResult result, bool isCopy = false) => result.Code switch
    {
        "created" => CreatedAtAction(nameof(Find), new { versionId = result.Version!.VersionId }, isCopy ? new { version = result.Version, omittedActivities = result.OmittedActivities ?? [] } : (object)result.Version),
        "updated" => Ok(result.Version),
        "not_found" => NotFound(new { code = result.Code, message = "No se encontró la versión." }),
        "duplicate_name" => Conflict(new { code = result.Code, message = "El nombre ya pertenece a otra ruta." }),
        "stale_version" => Conflict(new { code = result.Code, message = "La versión cambió. Recarga antes de continuar." }),
        "repetition_not_allowed" => Conflict(new { code = result.Code, message = "No se permiten actividades repetidas en la ruta." }),
        "requirement_not_allowed" => Conflict(new { code = result.Code, message = "El tipo de actividad no permite nuevos espacios reservados." }),
        "selection_unavailable" => Conflict(new { code = result.Code, message = "Una actividad ya no está disponible." }),
        "empty_after_omissions" => BadRequest(new { code = result.Code, message = "Agrega al menos una actividad o requisito.", omittedActivities = result.OmittedActivities ?? [] }),
        _ => BadRequest(new { code = "invalid_input", message = "Revisa el nombre y las actividades de la ruta." })
    };

    private ObjectResult Unavailable() => StatusCode(StatusCodes.Status503ServiceUnavailable,
        new { code = "routes_unavailable", message = "No fue posible consultar o guardar la ruta." });
}
