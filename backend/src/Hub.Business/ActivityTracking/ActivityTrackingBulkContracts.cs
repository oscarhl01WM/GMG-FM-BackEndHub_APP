using System.Text.Json;

namespace Hub.Business.ActivityTracking;

public sealed record BulkSelectionRequest(IReadOnlyList<Guid> AssignmentIds, string? Binding = null);
public sealed record BulkCriterionRequest(IReadOnlyList<BulkCriterionRow> Rows, string CriterionKind, JsonElement Value,
    bool CorrectionConfirmed = false, string? Binding = null);
public sealed record BulkCriterionRow(Guid AssignmentId, string? Version = null, bool Simulate = false,
    bool RequestSend = false, Guid? OperationId = null);
public sealed record BulkTrackingItem(Guid AssignmentId, string Status, string? CriterionKind = null, string? Version = null,
    string? Activity = null, string? Classification = null, IReadOnlyList<string>? MissingFields = null,
    bool RequiresCorrection = false, JsonElement? CurrentValue = null, bool Simulated = false,
    bool CanRequestSend = false, string? SendStatus = null, string? SendFailureCode = null, Guid? OperationId = null);

/// <summary>Opera cada asignación con su propia autorización y solicitud explícita de envío.</summary>
public interface IActivityTrackingBulkService
{
    Task<IReadOnlyList<BulkTrackingItem>> InspectAsync(Guid actorId, BulkSelectionRequest request, CancellationToken cancellationToken);
    Task<IReadOnlyList<BulkTrackingItem>> PreviewAsync(Guid actorId, BulkCriterionRequest request, CancellationToken cancellationToken);
    Task<IReadOnlyList<BulkTrackingItem>> SaveAsync(Guid actorId, BulkCriterionRequest request, CancellationToken cancellationToken);
}
