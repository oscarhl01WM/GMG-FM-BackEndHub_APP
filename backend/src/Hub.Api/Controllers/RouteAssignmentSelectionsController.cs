using System.Security.Claims;
using Hub.Business.RouteAssignments;
using Hub.Models.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Hub.Api.Controllers;

public sealed record CreateRouteSelectionInput(IReadOnlyList<Guid>? StudentIds);
public sealed record UpdateRouteSelectionInput(Guid ExpectedRevision, string? Change,
    IReadOnlyList<Guid>? StudentIds, RouteSelectionFilter? Filter);

[ApiController]
[Authorize(Roles = nameof(UserRole.SuperAdmin) + "," + nameof(UserRole.Coordination))]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("api/v1/route-assignment-selections")]
public sealed class RouteAssignmentSelectionsController(RouteAssignmentSelectionService selections,
    IRouteSelectionStore store, IEnumerable<IAssignmentBusinessContextSource> businessSources,
    RouteSelectionSource directory) : ControllerBase
{
    [HttpGet("/api/v1/route-assignment-candidates")]
    public async Task<IActionResult> Candidates([FromQuery] string? search, [FromQuery] string? specialty,
        [FromQuery] string? coordination, [FromQuery] int page = 1, CancellationToken token = default)
    {
        if (!TryActor(out var actor)) return Unauthorized();
        if (businessSources.Count() != 1) return BusinessSourcesUnavailable();
        try { return Ok(await directory.FindPageAsync(actor, new(search, specialty, coordination), page, token)); }
        catch (ArgumentException) { return BadRequest(new { code = "invalid_input" }); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { return Unavailable(); }
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateRouteSelectionInput? input, CancellationToken token)
    {
        if (!TryActor(out var actor)) return Unauthorized();
        if (businessSources.Count() != 1) return BusinessSourcesUnavailable();
        if (input?.StudentIds is null) return BadRequest(new { code = "invalid_input" });
        try { return StatusCode(201, Project(await selections.CreateAsync(actor, input.StudentIds, token))); }
        catch (RouteSelectionException error) { return Error(error.Code); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { return Unavailable(); }
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken token)
    {
        if (!TryActor(out var actor)) return Unauthorized();
        if (businessSources.Count() != 1) return BusinessSourcesUnavailable();
        try
        {
            var value = await store.FindForActorAsync(actor, id, token);
            return value is null ? NotFound(new { code = "selection_unavailable" }) : Ok(Project(value));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { return Unavailable(); }
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateRouteSelectionInput? input, CancellationToken token)
    {
        if (!TryActor(out var actor)) return Unauthorized();
        if (businessSources.Count() != 1) return BusinessSourcesUnavailable();
        if (input is null || !Enum.TryParse<RouteSelectionChange>(input.Change, true, out var change) ||
            !Enum.IsDefined(change) || input.StudentIds is null) return BadRequest(new { code = "invalid_input" });
        try { return Ok(Project(await selections.UpdateAsync(actor, id, input.ExpectedRevision, change, input.StudentIds, input.Filter, token))); }
        catch (RouteSelectionException error) { return Error(error.Code); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { return Unavailable(); }
    }

    private bool TryActor(out Guid actor) => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out actor) && actor != Guid.Empty;
    private static object Project(RouteSelectionSnapshot value) => new { selectionId = value.Id, value.Revision,
        selectedStudentIds = value.SelectedIds.OrderBy(x => x).ToArray() };
    private IActionResult Error(string code) => code switch
    {
        "invalid_input" => BadRequest(new { code }),
        "selection_unavailable" => NotFound(new { code }),
        "selection_changed" or "selection_ineligible" => Conflict(new { code }),
        _ => Unavailable()
    };
    private ObjectResult Unavailable() => StatusCode(503, new { code = "selection_source_unavailable", message = "No fue posible consultar la selección." });
    private ObjectResult BusinessSourcesUnavailable() => businessSources.Any() ? Unavailable() :
        StatusCode(503, new { code = "assignment_source_not_configured", message = "La asignación de rutas no está disponible en este ambiente." });
}
