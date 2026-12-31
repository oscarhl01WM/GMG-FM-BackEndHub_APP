using System.Security.Claims;
using Hub.Business.ActivityResults;
using Hub.Models.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Hub.Api.Controllers;

[ApiController]
[Authorize(Roles = nameof(UserRole.SuperAdmin) + "," + nameof(UserRole.Coordination))]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("api/v1")]
public sealed class ActivityResultsController(IGradeHistoryQuery history, IStudentActivityAssignmentQuery? assignments = null,
    IActivityResultQuery? results = null, IActivityResultMutationAuthorizer? mutation = null, SendRequestService? sends = null) : ControllerBase
{
    [HttpGet("students/{studentId:guid}/activity-assignments/result-summaries")]
    public async Task<IActionResult> GetAssignments(Guid studentId, [FromQuery] int offset = 0, [FromQuery] int limit = 50,
        CancellationToken cancellationToken = default)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var actorId) || actorId == Guid.Empty) return Unauthorized();
        if (assignments is null) return AssignmentsUnavailable();
        try
        {
            var result = await assignments.FindAsync(actorId, studentId, offset, limit, cancellationToken);
            return result.Code switch
            {
                "ok" when result.Page is not null => Ok(result.Page),
                "session_invalid" => Unauthorized(),
                "invalid_input" => BadRequest(new { code = result.Code, message = "Revisa la solicitud." }),
                "permission_denied" => StatusCode(403, new { code = result.Code, message = "No tiene permiso para consultar las actividades." }),
                _ => AssignmentsUnavailable()
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception) { return AssignmentsUnavailable(); }
    }
    [HttpGet("activity-assignments/{assignmentId:guid}/result")]
    public async Task<IActionResult> GetResult(Guid assignmentId, CancellationToken cancellationToken)
    {
        if (!TryActor(out var actorId)) return Unauthorized();
        if (results is null) return ResultUnavailable();
        try
        {
            var result = await results.FindAsync(actorId, assignmentId, cancellationToken);
            return result.Code == "ok" && result.Detail is not null ? Ok(result.Detail) : ResultError(result.Code);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception) { return ResultUnavailable(); }
    }

    [HttpPost("activity-assignments/{assignmentId:guid}/result/evaluation")]
    public async Task<IActionResult> EvaluateResult(Guid assignmentId, [FromBody] ActivityResultProposal? proposal, CancellationToken cancellationToken)
    {
        if (!TryActor(out var actorId)) return Unauthorized();
        if (!Valid(proposal)) return ResultError("invalid_input");
        if (results is null) return ResultUnavailable();
        try
        {
            var result = await results.EvaluateAsync(actorId, assignmentId, proposal!, cancellationToken);
            return result.Code == "ok" && result.Evaluation is not null ? Ok(result.Evaluation) :
                result.Code == "invalid_phone" && result.FieldId is { } fieldId ? InvalidPhone(fieldId) : ResultError(result.Code);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception) { return ResultUnavailable(); }
    }

    [HttpPut("activity-assignments/{assignmentId:guid}/result")]
    public async Task<IActionResult> SaveResult(Guid assignmentId, [FromBody] ActivityResultProposal? proposal, CancellationToken cancellationToken)
    {
        if (!TryActor(out var actorId)) return Unauthorized();
        if (!Valid(proposal)) return ResultError("invalid_input");
        if (mutation is null) return ResultUnavailable();
        try
        {
            var saved = await mutation.SaveAsync(actorId, assignmentId, proposal!.Version, proposal.Values,
                proposal.CorrectionConfirmed, cancellationToken);
            if (!saved.Decision.Allowed) return saved.DependenciesUnavailable ? ResultUnavailable() : ResultError("permission_denied");
            return saved.Value is null ? ResultUnavailable() : Ok(saved.Value);
        }
        catch (ActivityResultWriteException error) { return ResultError(error.Code); }
        catch (ActivityResultPhoneException error) { return InvalidPhone(error.FieldId); }
        catch (ArgumentException) { return ResultError("invalid_input"); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception) { return ResultUnavailable(); }
    }

    [HttpPost("activity-assignments/{assignmentId:guid}/result/send")]
    public async Task<IActionResult> SendResult(Guid assignmentId, [FromBody] ActivitySendProposal? proposal, CancellationToken cancellationToken)
    {
        if (!TryActor(out var actorId)) return Unauthorized();
        if (proposal is null) return ResultError("invalid_input");
        if (sends is null) return ResultUnavailable();
        try
        {
            var accepted = await sends.AcceptAsync(actorId, assignmentId, proposal, cancellationToken);
            if (!accepted.Decision.Allowed) return accepted.DependenciesUnavailable ? ResultUnavailable() : ResultError("permission_denied");
            return accepted.Value is null ? ResultUnavailable() : Accepted(accepted.Value);
        }
        catch (ActivityResultWriteException error) { return ResultError(error.Code); }
        catch (ActivityResultPhoneException error) { return InvalidPhone(error.FieldId); }
        catch (ArgumentException) { return ResultError("invalid_input"); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception) { return ResultUnavailable(); }
    }

    [HttpGet("activity-assignments/{assignmentId:guid}/result/send-operations/{operationId:guid}")]
    public async Task<IActionResult> GetSendOperation(Guid assignmentId, Guid operationId, CancellationToken cancellationToken)
    {
        if (!TryActor(out var actorId)) return Unauthorized();
        if (operationId == Guid.Empty) return ResultError("invalid_input");
        if (results is null) return ResultUnavailable();
        try
        {
            var result = await results.FindSendOperationAsync(actorId, assignmentId, operationId, cancellationToken);
            return result.Code == "ok" && result.Operation is not null ? Ok(result.Operation) : ResultError(result.Code);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception) { return ResultUnavailable(); }
    }

    private bool TryActor(out Guid actorId) => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out actorId) && actorId != Guid.Empty;
    private BadRequestObjectResult InvalidPhone(Guid fieldId) => BadRequest(new { code = "invalid_phone", fieldId, message = "El teléfono no tiene un formato válido." });
    private static bool Valid(ActivityResultProposal? proposal) => proposal?.Values is not null && ActivityResultWriteGuards.IsValidVersion(proposal.Version);
    private IActionResult ResultError(string code) => code switch
    {
        "session_invalid" => Unauthorized(),
        "invalid_input" => BadRequest(new { code, message = "Revisa los datos de la actividad." }),
        "permission_denied" => StatusCode(403, new { code, message = "No tiene permiso para esta actividad." }),
        "not_found" => NotFound(new { code, message = "No se encontró la actividad." }),
        "assignment_retired" or "result_version_conflict" or "correction_confirmation_required" or "send_not_ready" or
        "mapping_changed" => Conflict(new { code, message = "Las propiedades vinculadas de la actividad cambiaron. Revisa su configuración antes de enviar." }),
        "send_in_progress" or "send_resource_busy" or "send_operation_conflict" or "send_already_recorded" =>
            Conflict(new { code, message = "La actividad cambió o requiere confirmar la corrección." }),
        _ => ResultUnavailable()
    };
    private ObjectResult ResultUnavailable() => StatusCode(StatusCodes.Status503ServiceUnavailable,
        new { code = "result_unavailable", message = "No fue posible consultar o guardar el resultado. Inténtalo más tarde." });
    [HttpGet("activity-assignments/{assignmentId:guid}/result/grade-history")]
    public async Task<IActionResult> GetGradeHistory(Guid assignmentId, [FromQuery] int offset = 0, [FromQuery] int limit = 50,
        CancellationToken cancellationToken = default)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var actorId) || actorId == Guid.Empty) return Unauthorized();
        try
        {
            var result = await history.FindAsync(actorId, assignmentId, offset, limit, cancellationToken);
            return result.Code switch
            {
                "ok" when result.Page is not null => Ok(result.Page),
                "session_invalid" => Unauthorized(),
                "invalid_input" => BadRequest(new { code = result.Code, message = "Revisa la solicitud." }),
                "not_found" => NotFound(new { code = result.Code, message = "No se encontró la actividad." }),
                "permission_denied" => StatusCode(403, new { code = result.Code, message = "No tiene permiso para consultar el historial." }),
                _ => Unavailable()
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception) { return Unavailable(); }
    }

    private ObjectResult AssignmentsUnavailable() => StatusCode(StatusCodes.Status503ServiceUnavailable,
        new { code = "assignments_unavailable", message = "No fue posible consultar las actividades. Inténtalo más tarde." });
    private ObjectResult Unavailable() => StatusCode(StatusCodes.Status503ServiceUnavailable,
        new { code = "history_unavailable", message = "No fue posible consultar el historial. Inténtalo más tarde." });
}
