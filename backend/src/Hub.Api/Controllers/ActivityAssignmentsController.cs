using System.Security.Claims;
using Hub.Business.RouteAssignments;
using Hub.Models.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Hub.Api.Controllers;

public sealed record ActivityRetirementInput(string? Reason);
public sealed record StudentAssignmentsView(Guid ActorId, IReadOnlyList<StudentActivityAssignmentView> Assignments,
    IReadOnlyList<StudentRouteAssignmentHistoryView> RouteAssignments, StudentRouteRevisionView? CurrentRoute, bool CanAssignActivities);

[ApiController]
[Authorize(Roles = nameof(UserRole.SuperAdmin) + "," + nameof(UserRole.Coordination))]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("api/v1")]
public sealed class ActivityAssignmentsController(ActivityAssignmentRetirementGateway retirement,
    IStudentActivityAssignmentsQuery assignments) : ControllerBase
{
    [HttpGet("students/{studentId:guid}/activity-assignments", Name = "getStudentAssignmentsWithAdditionalCapabilities")]
    [ProducesResponseType<StudentAssignmentsView>(200)]
    public async Task<IActionResult> List(Guid studentId, CancellationToken cancellationToken)
    {
        if (!TryActor(out var actorId)) return Unauthorized();
        try
        {
            var result = await assignments.FindAsync(actorId, studentId, cancellationToken);
            return result.Code switch
            {
                "ok" => Ok(new { actorId, assignments = result.Assignments, routeAssignments = result.RouteAssignments, currentRoute = result.CurrentRoute,
                    canAssignActivities = result.CanAssignActivities }),
                "invalid_input" => BadRequest(new { code = result.Code }),
                "permission_denied" => StatusCode(403, new { code = result.Code }),
                _ => Unavailable()
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception) { return Unavailable(); }
    }

    [HttpPost("activity-assignments/{assignmentId:guid}/retirements")]
    public async Task<IActionResult> Retire(Guid assignmentId, [FromBody] ActivityRetirementInput? input,
        CancellationToken cancellationToken)
    {
        if (!TryActor(out var actorId)) return Unauthorized();
        var keys = Request.Headers["Idempotency-Key"];
        if (assignmentId == Guid.Empty || input is null || keys.Count != 1 || string.IsNullOrWhiteSpace(keys[0]))
            return BadRequest(new { code = "invalid_input" });
        var result = await retirement.RetireAsync(new(actorId, assignmentId, keys[0]!, input.Reason), cancellationToken);
        return result.Code switch
        {
            "retired" or "replayed" => NoContent(),
            "invalid_input" => BadRequest(new { code = result.Code }),
            "not_found" => NotFound(new { code = result.Code }),
            "permission_denied" => StatusCode(403, new { code = result.Code }),
            "send_in_progress" => Conflict(new { code = result.Code, message = "Espera a que se resuelva el envío a HubSpot antes de retirar la actividad." }),
            "assignment_already_retired" or "idempotency_conflict" or "business_changed" => Conflict(new { code = result.Code }),
            _ => Unavailable()
        };
    }

    private bool TryActor(out Guid actorId) =>
        Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out actorId) && actorId != Guid.Empty;

    private ObjectResult Unavailable() => StatusCode(StatusCodes.Status503ServiceUnavailable,
        new { code = "source_unavailable", message = "No fue posible completar la solicitud. Inténtalo de nuevo." });
}
