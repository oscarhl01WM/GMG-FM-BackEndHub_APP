using System.Security.Claims;
using Hub.Business.DirectActivityAssignments;
using Hub.Business.RouteAssignments;
using Hub.Models.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Hub.Api.Controllers;

[ApiController]
[DirectAssignmentValidation]
[Authorize(Roles = nameof(UserRole.SuperAdmin) + "," + nameof(UserRole.Coordination))]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[ProducesResponseType<DirectAssignmentError>(400)]
[ProducesResponseType<DirectAssignmentError>(403)]
[ProducesResponseType<DirectAssignmentError>(409)]
[ProducesResponseType<DirectAssignmentError>(503)]
[Route("api/v1")]
public sealed class DirectActivityAssignmentsController(IDirectActivityAssignmentCatalog catalog,
    DirectActivityAssignmentReviewService reviews, DirectActivityAssignmentService assignments,
    IRouteSelectionSource? candidates = null, DirectActivityAssignmentBatchService? batches = null) : ControllerBase
{
    [HttpGet("activity-assignment-candidate-ids", Name = "getAdditionalActivityCandidateIds")]
    [ProducesResponseType<DirectCandidateIdsView>(200)]
    public Task<IActionResult> CandidateIds([FromQuery] string? search, [FromQuery] string? specialty,
        [FromQuery] string? coordination, CancellationToken cancellationToken) => HandleAsync(async actor =>
        {
            if (candidates is null) throw new DirectAssignmentException("source_unavailable", DirectFailureScope.Shared);
            return new DirectCandidateIdsView(await candidates.FindAllFilteredAsync(actor, new(search, specialty, coordination), cancellationToken));
        }, false, cancellationToken);

    [HttpPost("activity-assignment-reviews", Name = "reviewAdditionalActivitiesForGroup")]
    [ProducesResponseType<DirectReviewView>(200)]
    public Task<IActionResult> ReviewGroup([FromBody] DirectReviewInput? input, CancellationToken cancellationToken) =>
        HandleAsync(async actor => await reviews.ReviewAsync(actor, input!, cancellationToken), false, cancellationToken);

    [HttpPost("activity-assignments/batches", Name = "assignAdditionalActivitiesToGroup")]
    [ProducesResponseType<DirectBatchConfirmationResult>(200)]
    public Task<IActionResult> ConfirmBatch([FromBody] DirectBatchConfirmationInput? input, CancellationToken cancellationToken) =>
        HandleAsync(async actor => batches is null ? throw new DirectAssignmentException("source_unavailable", DirectFailureScope.Shared) :
            await batches.ConfirmAsync(actor, input!, cancellationToken), true, cancellationToken);

    [HttpGet("activity-assignment-catalog", Name = "getDirectActivityCatalog")]
    [ProducesResponseType<DirectCatalogPage>(200)]
    public Task<IActionResult> Catalog([FromQuery] string? search = null, [FromQuery] int page = 1,
        [FromQuery] string? expectedCatalogRevision = null, CancellationToken cancellationToken = default) =>
        HandleAsync(async _ => await catalog.FindPageAsync(search, page, expectedCatalogRevision, cancellationToken), false, cancellationToken);

    [HttpPost("students/{studentId:guid}/activity-assignment-reviews", Name = "reviewAdditionalActivitiesForStudent")]
    [ProducesResponseType<DirectReviewView>(200)]
    public Task<IActionResult> Review(Guid studentId, [FromBody] DirectSingleReviewInput? input, CancellationToken cancellationToken) =>
        HandleAsync(async actor => await reviews.ReviewAsync(actor, new([studentId], input?.ActivityIds!), cancellationToken), false, cancellationToken);

    [HttpPost("students/{studentId:guid}/activity-assignments", Name = "assignAdditionalActivitiesToStudent")]
    [ProducesResponseType<DirectConfirmationResult>(200)]
    public Task<IActionResult> Confirm(Guid studentId, [FromBody] DirectSingleConfirmationInput? input, CancellationToken cancellationToken) =>
        HandleAsync(async actor => await assignments.ConfirmAsync(actor, studentId, input!, cancellationToken), true, cancellationToken);

    private async Task<IActionResult> HandleAsync(Func<Guid, Task<object>> work, bool confirmation, CancellationToken token)
    {
        Response.Headers.CacheControl = "no-store";
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var actor) || actor == Guid.Empty ||
            !Guid.TryParse(User.FindFirstValue("sid"), out var sid) || sid == Guid.Empty) return Unauthorized();
        try { return Ok(await work(actor)); }
        catch (DirectAssignmentException error) { return Error(error); }
        catch (UnauthorizedAccessException) { return Error(new("permission_denied")); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { return Error(new("source_unavailable", DirectFailureScope.Shared, confirmation)); }
    }

    private IActionResult Error(DirectAssignmentException error)
    {
        var body = new DirectAssignmentError(error.Code, error.OutcomeUnknown
            ? "No pudimos confirmar el resultado. Consulta las actividades asignadas antes de realizar una nueva selección."
            : error.Code is "business_changed" or "catalog_changed" or "activity_hidden" or "activity_configuration_invalid" or "catalog_set_changed"
                ? "La información cambió. Solicita una revisión nueva antes de confirmar."
                : "No fue posible completar la solicitud de actividades.", error.Outcome);
        return error.Code switch
        {
            "invalid_input" => BadRequest(body),
            "session_invalid" => Unauthorized(body),
            "permission_denied" or "business_ineligible" => StatusCode(403, body),
            "not_found" => NotFound(body),
            "business_changed" or "catalog_changed" or "activity_hidden" or "activity_configuration_invalid" or "catalog_set_changed" => Conflict(body),
            _ => StatusCode(503, body)
        };
    }
}

/// <summary>Conserva el contrato de error de RUT-04 también ante JSON, GUID o listas no vinculables.</summary>
public sealed class DirectAssignmentValidationAttribute : ActionFilterAttribute
{
    public DirectAssignmentValidationAttribute() => Order = -3000;
    public override void OnActionExecuting(ActionExecutingContext context)
    {
        if (context.ModelState.IsValid) return;
        context.HttpContext.Response.Headers.CacheControl = "no-store";
        context.Result = new BadRequestObjectResult(new DirectAssignmentError("invalid_input", "Revisa los datos de la solicitud.", "not_applied"));
    }
}
