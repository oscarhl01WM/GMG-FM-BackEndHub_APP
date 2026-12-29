using System.Security.Claims;
using Hub.Business.RouteAssignments;
using Hub.Models.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Hub.Api.Controllers;

public sealed record ConfirmRouteAssignmentInput(bool? ConfirmReplacements);
public sealed record ManualRouteLinkInput(Guid ActivityAssignmentId, string ExpectedVersion);
public sealed record ManualRouteNewActivityInput(Guid ActivityId, string ExpectedVersion, string ExpectedCatalogVersion);

[ApiController]
[Authorize(Roles = nameof(UserRole.SuperAdmin) + "," + nameof(UserRole.Coordination))]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("api/v1")]
public sealed class RouteAssignmentsController(
    IRouteAssignmentConfirmationGateway confirmation,
    IRouteAssignmentOperationQuery operations,
    ManualRouteLinkService? manualLinks = null,
    IManualRouteLinkCandidatesQuery? manualCandidates = null,
    IStudentRouteQuery? studentRoutes = null) : ControllerBase
{
    [HttpPost("route-assignment-previews/{previewId:guid}/confirmations")]
    public async Task<IActionResult> Confirm(Guid previewId, [FromBody] ConfirmRouteAssignmentInput? input,
        CancellationToken cancellationToken)
    {
        if (!TryActor(out var actorId)) return Unauthorized();
        var keys = Request.Headers["Idempotency-Key"];
        if (previewId == Guid.Empty || input?.ConfirmReplacements is null || keys.Count != 1 ||
            string.IsNullOrWhiteSpace(keys[0])) return BadRequest(new { code = "invalid_input", message = "Revisa la solicitud." });
        try
        {
            var result = await confirmation.ConfirmAsync(new RouteConfirmationRequest(
                actorId, previewId, keys[0]!, input.ConfirmReplacements.Value), cancellationToken);
            return result.Code switch
            {
                "applied" or "already_assigned" or "completed" => Ok(new { result.OperationId, code = result.Code }),
                "processing" => Accepted(new { result.OperationId, code = result.Code }),
                "permission_denied" => StatusCode(403, new { code = result.Code, message = "No tiene permiso para asignar la ruta.", result.OperationId }),
                "review_unavailable" => NotFound(new { code = result.Code, message = "No se encontró la revisión." }),
                "route_changed" or "review_changed" or "business_changed" or "catalog_changed" or "idempotency_conflict" or
                    "replacement_not_confirmed" or "duplicate_route_activity" =>
                    Conflict(new { code = result.Code, message = "La revisión cambió o no puede confirmarse.", result.OperationId }),
                "empty_route" or "route_activity_hidden" or "activity_configuration_invalid" =>
                    UnprocessableEntity(new { code = result.Code, message = "La ruta contiene unidades que no pueden asignarse.", result.OperationId }),
                "invalid_input" => BadRequest(new { code = result.Code, message = "Revisa la solicitud." }),
                _ => Unavailable(result.Code, result.OperationId)
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception) { return Unavailable("confirmation_unavailable"); }
    }

    [HttpGet("route-assignment-operations/{operationId:guid}")]
    public async Task<IActionResult> GetOperation(Guid operationId, CancellationToken cancellationToken)
    {
        if (!TryActor(out var actorId)) return Unauthorized();
        try
        {
            var result = await operations.FindAsync(actorId, operationId, cancellationToken);
            return result.Code switch
            {
                "ok" => Ok(result.Operation),
                "not_found" => NotFound(new { code = result.Code, message = "No se encontró la operación." }),
                "permission_denied" => StatusCode(403, new { code = result.Code, message = "No tiene permiso para consultar la operación." }),
                "invalid_input" => BadRequest(new { code = result.Code, message = "Revisa la solicitud." }),
                _ => Unavailable(result.Code)
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception) { return Unavailable("operation_unavailable"); }
    }

    [HttpGet("students/{studentId:guid}/route-assignment")]
    public async Task<IActionResult> GetStudentRoute(Guid studentId, CancellationToken cancellationToken)
    {
        if (!TryActor(out var actorId)) return Unauthorized();
        if (studentRoutes is null) return Unavailable("source_unavailable");
        try
        {
            var result = await studentRoutes.FindAsync(actorId, studentId, cancellationToken);
            return result.Code switch
            {
                "ok" => Ok(new { route = result.Route }),
                "invalid_input" => BadRequest(new { code = result.Code, message = "Revisa la solicitud." }),
                "permission_denied" => StatusCode(403, new { code = result.Code, message = "No tiene permiso para consultar la ruta." }),
                "route_changed" => Conflict(new { code = result.Code, message = "La ruta cambió. Vuelve a consultar." }),
                _ => Unavailable(result.Code)
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception) { return Unavailable("source_unavailable"); }
    }

    [HttpPut("route-assignments/{routeAssignmentId:guid}/units/{unitId:guid}/activity-link")]
    public async Task<IActionResult> Link(Guid routeAssignmentId, Guid unitId,
        [FromBody] ManualRouteLinkInput? input, CancellationToken cancellationToken)
    {
        if (!TryActor(out var actorId)) return Unauthorized();
        if (input is null || input.ActivityAssignmentId == Guid.Empty || string.IsNullOrWhiteSpace(input.ExpectedVersion))
            return BadRequest(new { code = "invalid_input", message = "Revisa la solicitud." });
        return await ChangeLink(new(actorId, routeAssignmentId, unitId, input.ExpectedVersion, input.ActivityAssignmentId), cancellationToken);
    }

    [HttpGet("route-assignments/{routeAssignmentId:guid}/units/{unitId:guid}/activity-link-candidates")]
    public async Task<IActionResult> GetLinkCandidates(Guid routeAssignmentId, Guid unitId,
        [FromQuery] Guid? candidateSetToken, [FromQuery] int page = 1, [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        if (!TryActor(out var actorId)) return Unauthorized();
        if (manualCandidates is null) return Unavailable("source_unavailable");
        try
        {
            var result = await manualCandidates.FindAsync(new(actorId, routeAssignmentId, unitId,
                candidateSetToken, page, pageSize), cancellationToken);
            return result.Code switch
            {
                "ok" => Ok(result.Page),
                "invalid_input" => BadRequest(new { code = result.Code, message = "Revisa la solicitud." }),
                "permission_denied" => StatusCode(403, new { code = result.Code, message = "No tiene permiso para modificar la ruta." }),
                "not_found" or "unit_not_found" => NotFound(new { code = result.Code, message = "No se encontró la unidad." }),
                "route_changed" or "route_not_active" or "unit_already_linked" or "candidate_set_changed" =>
                    Conflict(new { code = result.Code, message = "La ruta o las candidatas cambiaron. Vuelve a consultar." }),
                _ => Unavailable(result.Code)
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception) { return Unavailable("source_unavailable"); }
    }

    [HttpPost("route-assignments/{routeAssignmentId:guid}/units/{unitId:guid}/activity-link")]
    public async Task<IActionResult> AssignAndLink(Guid routeAssignmentId, Guid unitId,
        [FromBody] ManualRouteNewActivityInput? input, CancellationToken cancellationToken)
    {
        if (!TryActor(out var actorId)) return Unauthorized();
        if (input is null || input.ActivityId == Guid.Empty || string.IsNullOrWhiteSpace(input.ExpectedVersion) ||
            string.IsNullOrWhiteSpace(input.ExpectedCatalogVersion))
            return BadRequest(new { code = "invalid_input", message = "Revisa la solicitud." });
        return await ChangeLink(new(actorId, routeAssignmentId, unitId, input.ExpectedVersion, null,
            input.ActivityId, input.ExpectedCatalogVersion), cancellationToken);
    }

    [HttpDelete("route-assignments/{routeAssignmentId:guid}/units/{unitId:guid}/activity-link")]
    public async Task<IActionResult> Unlink(Guid routeAssignmentId, Guid unitId, CancellationToken cancellationToken)
    {
        if (!TryActor(out var actorId)) return Unauthorized();
        var headers = Request.Headers.IfMatch;
        if (headers.Count != 1 || string.IsNullOrWhiteSpace(headers[0]))
            return BadRequest(new { code = "invalid_input", message = "Indica la versión de la ruta." });
        var version = headers[0]!.Trim();
        if (version.Length >= 2 && version[0] == '"' && version[^1] == '"') version = version[1..^1];
        return await ChangeLink(new(actorId, routeAssignmentId, unitId, version, null), cancellationToken);
    }

    private async Task<IActionResult> ChangeLink(ManualRouteLinkRequest request, CancellationToken cancellationToken)
    {
        if (manualLinks is null) return Unavailable("link_unavailable");
        try
        {
            var code = await manualLinks.ChangeAsync(request, cancellationToken);
            return code switch
            {
                "applied" => NoContent(),
                "invalid_input" => BadRequest(new { code, message = "Revisa la solicitud." }),
                "permission_denied" => StatusCode(403, new { code, message = "No tiene permiso para modificar la ruta." }),
                "not_found" or "unit_not_found" => NotFound(new { code, message = "No se encontró la unidad." }),
                "route_changed" or "route_not_active" or "unit_already_linked" or "link_changed" or
                    "activity_unavailable" or "activity_incompatible" or "activity_already_linked" or
                    "activity_already_assigned" or "activity_requires_concrete_unit" or "catalog_changed" or
                    "route_activity_hidden" or "activity_configuration_invalid" =>
                    Conflict(new { code, message = "La ruta o la actividad cambiaron. Actualiza la información." }),
                _ => Unavailable(code)
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception) { return Unavailable("link_unavailable"); }
    }

    private bool TryActor(out Guid actorId) =>
        Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out actorId) && actorId != Guid.Empty;

    private ObjectResult Unavailable(string code, Guid? operationId = null) => StatusCode(StatusCodes.Status503ServiceUnavailable,
        new { code, message = "No fue posible completar la solicitud. Inténtalo de nuevo más tarde.", operationId });
}
