using System.Security.Claims;
using System.Text.Json;
using Hub.Business.ActivityTypes;
using Hub.Business.Activities;
using Hub.Models.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Hub.Api.Controllers;

[ApiController]
[Authorize(Roles = nameof(UserRole.SuperAdmin))]
[Route("api/v1/activities")]
public sealed class ActivitiesController(IActivityCatalogRepository catalog, SynchronizeActivitiesService synchronization) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<ActivityListItem>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> List(CancellationToken cancellationToken)
    {
        try { return Ok(await catalog.ListAsync(cancellationToken)); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception) { return Unavailable(); }
    }

    [HttpPost("synchronizations")]
    [ProducesResponseType(typeof(ActivitySynchronizationResult), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Synchronize(CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var actorId) || actorId == Guid.Empty)
            return Unauthorized();
        try { return Ok(await synchronization.SynchronizeAsync(actorId, cancellationToken)); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception) { return Unavailable(); }
    }


    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(ActivityDetail), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Find(Guid id, CancellationToken cancellationToken)
    {
        try
        {
            var item = await catalog.FindAsync(id, cancellationToken);
            return item is null ? NotFound(new { code = "not_found", message = "No se encontró la actividad." }) : Ok(item);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception) { return Unavailable(); }
    }

    [HttpPut("{id:guid}/configuration")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> UpdateConfiguration(Guid id, [FromBody] UpdateActivityConfigurationRequest request,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var actorId) || actorId == Guid.Empty)
            return Unauthorized();
        if (request?.SpecialProperties is null || !ActivityCriteriaRules.IsValid(request.Criteria) || string.IsNullOrEmpty(request.Version))
            return BadRequest(new { code = "invalid_input", message = "Revisa los datos proporcionados." });
        byte[] version;
        try { version = Convert.FromBase64String(request.Version); }
        catch (FormatException) { return BadRequest(new { code = "invalid_input", message = "Revisa los datos proporcionados." }); }
        if (version.Length != 8) return BadRequest(new { code = "invalid_input", message = "Revisa los datos proporcionados." });
        try
        {
            var json = JsonSerializer.Serialize(request.SpecialProperties, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            var criteria = JsonSerializer.Serialize(request.Criteria, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            var result = await catalog.UpdateAsync(id, version, json, criteria, request.CompanyInternalName, actorId, cancellationToken);
            return result switch
            {
                ActivityConfigurationWriteResult.Saved => NoContent(),
                ActivityConfigurationWriteResult.NotFound => NotFound(new { code = "not_found", message = "No se encontró la actividad." }),
                ActivityConfigurationWriteResult.Conflict => Conflict(new { code = "conflict", message = "La actividad cambió. Recarga y vuelve a intentarlo." }),
                _ => BadRequest(new { code = "invalid_configuration", message = "Revisa las propiedades configuradas." })
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception) { return Unavailable(); }
    }

    private ObjectResult Unavailable() => StatusCode(StatusCodes.Status503ServiceUnavailable,
        new { code = "catalog_unavailable", message = "No fue posible consultar o actualizar el catálogo." });
}

public sealed record UpdateActivityConfigurationRequest(string? Version, IReadOnlyList<SpecialPropertyView>? SpecialProperties, IReadOnlyList<ActivityCriterion>? Criteria, string? CompanyInternalName);
