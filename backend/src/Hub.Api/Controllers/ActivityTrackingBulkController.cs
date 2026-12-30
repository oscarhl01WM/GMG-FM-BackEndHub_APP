using System.Security.Claims;
using Hub.Business.ActivityTracking;
using Hub.Models.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.DataProtection;

namespace Hub.Api.Controllers;

[ApiController]
[Authorize(Roles = nameof(UserRole.SuperAdmin) + "," + nameof(UserRole.Coordination))]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("api/v1/activity-tracking/bulk")]
public sealed class ActivityTrackingBulkController(IActivityTrackingBulkService service, IDataProtectionProvider protection) : ControllerBase
{
    [HttpPost("inspect")]
    public async Task<IActionResult> Inspect([FromBody] BulkSelectionRequest request, CancellationToken token)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var actor) || actor == Guid.Empty ||
            !Guid.TryParse(User.FindFirstValue("sid"), out var session) || session == Guid.Empty) return Unauthorized();
        var protector = protection.CreateProtector("ActivityTracking.SelectionSession.v1");
        var binding = $"{actor:D}:{session:D}";
        if (request.Binding is not null)
        {
            try { if (protector.Unprotect(request.Binding) != binding) return Conflict(new { code = "selection_session_changed" }); }
            catch (System.Security.Cryptography.CryptographicException) { return Conflict(new { code = "selection_session_changed" }); }
        }
        try { return Ok(new { binding = protector.Protect(binding), items = await service.InspectAsync(actor, request, token) }); }
        catch (ArgumentException) { return BadRequest(new { code = "invalid_input", message = "Revisa la selección." }); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { return StatusCode(503, new { code = "unavailable", message = "No fue posible verificar la selección." }); }
    }

    [HttpPost("preview")]
    public Task<IActionResult> Preview([FromBody] BulkCriterionRequest request, CancellationToken token) =>
        Execute(request.Binding, actor => service.PreviewAsync(actor, request, token));

    [HttpPost("save")]
    public Task<IActionResult> Save([FromBody] BulkCriterionRequest request, CancellationToken token) =>
        Execute(request.Binding, actor => service.SaveAsync(actor, request, token));

    private async Task<IActionResult> Execute(string? suppliedBinding, Func<Guid, Task<IReadOnlyList<BulkTrackingItem>>> action)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var actor) || actor == Guid.Empty ||
            !Guid.TryParse(User.FindFirstValue("sid"), out var session) || session == Guid.Empty) return Unauthorized();
        try
        {
            if (suppliedBinding is null || protection.CreateProtector("ActivityTracking.SelectionSession.v1").Unprotect(suppliedBinding) != $"{actor:D}:{session:D}")
                return Conflict(new { code = "selection_session_changed" });
        }
        catch (System.Security.Cryptography.CryptographicException) { return Conflict(new { code = "selection_session_changed" }); }
        try { return Ok(await action(actor)); }
        catch (ArgumentException) { return BadRequest(new { code = "invalid_input", message = "Revisa la selección y el criterio." }); }
        catch (OperationCanceledException) when (HttpContext.RequestAborted.IsCancellationRequested) { throw; }
        catch (Exception) { return StatusCode(503, new { code = "unavailable", message = "No fue posible completar la operación." }); }
    }
}
