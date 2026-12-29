using System.Security.Claims;
using Hub.Business.RouteAssignments;
using Hub.Models.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Hub.Api.Controllers;

public sealed record CreateRouteAssignmentPreviewInput(Guid SelectionId, Guid SelectionRevision,
    Guid RouteVersionId, IReadOnlyList<Guid>? ExcludedActivityIds);

[ApiController]
[Authorize(Roles = nameof(UserRole.SuperAdmin) + "," + nameof(UserRole.Coordination))]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("api/v1/route-assignment-previews")]
public sealed class RouteAssignmentPreviewsController(RouteAssignmentReviewService reviews) : ControllerBase
{
    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateRouteAssignmentPreviewInput? input, CancellationToken token)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var actor) || actor == Guid.Empty) return Unauthorized();
        if (input?.ExcludedActivityIds is null) return BadRequest(new { code = "invalid_input" });
        try
        {
            var result = await reviews.CreateAsync(new(actor, input.SelectionId, input.SelectionRevision,
                input.RouteVersionId, input.ExcludedActivityIds), token);
            return StatusCode(201, result);
        }
        catch (RoutePreviewException error)
        {
            return error.Code switch
            {
                "invalid_input" => BadRequest(new { code = error.Code }),
                "selection_unavailable" or "route_not_found" => NotFound(new { code = error.Code }),
                "selection_changed" or "route_changed" or "route_inactive" or "duplicate_route_activity" => Conflict(new { code = error.Code }),
                "empty_route" or "route_activity_hidden" or "activity_configuration_invalid" => UnprocessableEntity(new { code = error.Code }),
                _ => StatusCode(503, new { code = error.Code, message = "No fue posible revisar la selección." })
            };
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { return StatusCode(503, new { code = "review_unavailable", message = "No fue posible revisar la selección." }); }
    }
}
