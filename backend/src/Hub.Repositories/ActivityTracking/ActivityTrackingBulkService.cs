using System.Text.Json;
using Hub.Business.ActivityResults;
using Hub.Business.ActivityTracking;
using Microsoft.Extensions.DependencyInjection;

namespace Hub.Repositories.ActivityTracking;

/// <summary>Revalida cada fila y mantiene una transacción independiente por asignación.</summary>
public sealed class ActivityTrackingBulkService(IServiceScopeFactory scopes) : IActivityTrackingBulkService
{
    public async Task<IReadOnlyList<BulkTrackingItem>> InspectAsync(Guid actorId, BulkSelectionRequest request, CancellationToken cancellationToken)
    {
        ValidateIds(request.AssignmentIds);
        var items = new List<BulkTrackingItem>();
        foreach (var id in request.AssignmentIds)
        {
            var detail = await ReadAsync(actorId, id, cancellationToken);
            items.Add(detail is null || !detail.CanEdit ? new(id, "unavailable") :
                new(id, "available", detail.Criterion.Kind, detail.Version, detail.ActivityName));
        }
        return items;
    }

    public async Task<IReadOnlyList<BulkTrackingItem>> PreviewAsync(Guid actorId, BulkCriterionRequest request, CancellationToken cancellationToken)
    {
        ValidateRequest(request);
        var details = await ReadAllAsync(actorId, request, cancellationToken);
        ValidateKinds(request, details);
        var items = new List<BulkTrackingItem>();
        foreach (var row in request.Rows)
        {
            var detail = details[row.AssignmentId];
            if (detail is null || !detail.CanEdit) { items.Add(new(row.AssignmentId, "unavailable")); continue; }
            if (row.Version is not null && row.Version != detail.Version) { items.Add(new(row.AssignmentId, "conflict", CurrentValue: detail.Values.CriterionValue)); continue; }
            // SEG-04 protege temporalmente el criterio mientras el envío no tenga un resultado definitivo.
            if (detail.HasTemporarySendProtection && !Equal(detail.Values.CriterionValue, request.Value))
            { items.Add(new(row.AssignmentId, "unavailable")); continue; }
            var proposed = detail.Values with { CriterionValue = request.Value };
            try
            {
                var config = new AssignmentResultConfiguration(detail.Criterion, detail.Template);
                var evaluation = ActivityResultEvaluator.Evaluate(config, proposed, detail.Values);
                var names = detail.Template.SpecialProperties.Select(field => (field.Id, field.Name))
                    .Concat(detail.Template.LocalFields.Select(field => (field.Id, field.Name))).ToDictionary(pair => pair.Id, pair => pair.Name);
                var missing = evaluation.MissingRequiredFieldIds.Select(id => names[id]).ToArray();
                var classification = evaluation.CriterionState == "passed" ? evaluation.WouldComplete ? "complete" : "partial" : "failed";
                var correction = detail.HasConfirmedSync && !Equal(detail.Values.CriterionValue, request.Value);
                (bool CanSend, bool AlreadySynced) send = evaluation.WouldComplete ? await CheckSendAsync(actorId, row.AssignmentId,
                    new ActivityResultProposal(detail.Version, proposed, correction), cancellationToken) : (false, false);
                items.Add(new(row.AssignmentId, "available", detail.Criterion.Kind, detail.Version, detail.ActivityName,
                    classification, missing, correction, detail.Values.CriterionValue, CanRequestSend: send.CanSend,
                    SendStatus: evaluation.WouldComplete && !send.CanSend ? send.AlreadySynced ? "already_synced" : "unavailable" : null));
            }
            catch (ArgumentException) { items.Add(new(row.AssignmentId, "invalid")); }
        }
        return items;
    }

    public async Task<IReadOnlyList<BulkTrackingItem>> SaveAsync(Guid actorId, BulkCriterionRequest request, CancellationToken cancellationToken)
    {
        ValidateRequest(request);
        var details = await ReadAllAsync(actorId, request, cancellationToken);
        ValidateKinds(request, details);
        var items = new List<BulkTrackingItem>();
        foreach (var row in request.Rows)
        {
            var detail = details[row.AssignmentId];
            if (detail is null || !detail.CanEdit) { items.Add(new(row.AssignmentId, "unavailable")); continue; }
            if (row.Version is null || row.Version != detail.Version) { items.Add(new(row.AssignmentId, "conflict", CurrentValue: detail.Values.CriterionValue)); continue; }
            try
            {
                var values = detail.Values with { CriterionValue = request.Value };
                if (!row.RequestSend)
                {
                    items.Add(await SaveLocalAsync(actorId, row, values, request.CorrectionConfirmed, null, cancellationToken));
                    continue;
                }
                var evaluation = ActivityResultEvaluator.Evaluate(new AssignmentResultConfiguration(detail.Criterion, detail.Template), values, detail.Values);
                if (!evaluation.WouldComplete)
                {
                    items.Add(await SaveLocalAsync(actorId, row, values, request.CorrectionConfirmed, "send_not_ready", cancellationToken));
                    continue;
                }
                var unchanged = Equal(detail.Values.CriterionValue, request.Value);
                var proposal = new ActivitySendProposal(row.OperationId!.Value, unchanged ? "saved" : "saveAndSend", row.Version,
                    unchanged ? null : values, !unchanged && request.CorrectionConfirmed);
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var sender = scope.ServiceProvider.GetRequiredService<IActivitySendRequestService>();
                    var accepted = await sender.AcceptAsync(actorId, row.AssignmentId, proposal, cancellationToken);
                    if (!accepted.Decision.Allowed) { items.Add(new(row.AssignmentId, "unavailable")); continue; }
                    if (accepted.Value is null) { items.Add(new(row.AssignmentId, "indeterminate")); continue; }
                    items.Add(new(row.AssignmentId, unchanged ? "unchanged" : "saved",
                        SendStatus: accepted.Value.State, OperationId: accepted.Value.OperationId));
                }
                catch (ActivityResultWriteException error) when (IsSendRejection(error.Code))
                {
                    // La excepción tipada se propaga tras descartar la transacción de aceptación.
                    items.Add(await SaveLocalAsync(actorId, row, values, request.CorrectionConfirmed, error.Code, cancellationToken));
                }
            }
            catch (ActivityResultWriteException error) { items.Add(new(row.AssignmentId, error.Code)); }
            catch (ArgumentException) { items.Add(new(row.AssignmentId, "invalid")); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception) { items.Add(new(row.AssignmentId, "indeterminate")); }
        }
        return items;
    }

    private async Task<BulkTrackingItem> SaveLocalAsync(Guid actorId, BulkCriterionRow row, ActivityResultValues values,
        bool correctionConfirmed, string? sendFailure, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        var authorizer = scope.ServiceProvider.GetRequiredService<IBulkActivityResultMutationAuthorizer>();
        var saved = await authorizer.SaveAsync(actorId, row.AssignmentId, row.Version!, values, correctionConfirmed, token);
        if (!saved.Decision.Allowed) return new(row.AssignmentId, "unavailable");
        if (saved.Value is null) return new(row.AssignmentId, "indeterminate");
        return new(row.AssignmentId, saved.Value.Unchanged ? "unchanged" : "saved",
            SendStatus: sendFailure is null ? null : "rejected", SendFailureCode: sendFailure);
    }

    private async Task<(bool CanSend, bool AlreadySynced)> CheckSendAsync(Guid actorId, Guid assignmentId, ActivityResultProposal proposal, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        try
        {
            var query = scope.ServiceProvider.GetRequiredService<IActivityResultQuery>();
            var evaluation = await query.EvaluateAsync(actorId, assignmentId, proposal, token);
            return evaluation.Code == "ok" && evaluation.Evaluation is not null
                ? (evaluation.Evaluation.CanRequestSend, evaluation.ContentAlreadySynced) : (false, false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { return (false, false); }
    }

    private static bool IsSendRejection(string code) => code is "send_unavailable" or "send_not_ready" or
        "mapping_changed" or "send_resource_busy" or "send_in_progress" or "send_already_recorded";

    private async Task<Dictionary<Guid, ActivityResultDetail?>> ReadAllAsync(Guid actorId, BulkCriterionRequest request, CancellationToken token)
    {
        var result = new Dictionary<Guid, ActivityResultDetail?>();
        foreach (var row in request.Rows) result.Add(row.AssignmentId, await ReadAsync(actorId, row.AssignmentId, token));
        return result;
    }

    private async Task<ActivityResultDetail?> ReadAsync(Guid actorId, Guid id, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        try
        {
            var query = scope.ServiceProvider.GetRequiredService<IActivityResultQuery>();
            var result = await query.FindAsync(actorId, id, token);
            return result.Code == "ok" ? result.Detail : null;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { return null; }
    }

    private static void ValidateIds(IReadOnlyList<Guid>? ids)
    {
        if (ids is null || ids.Count == 0 || ids.Any(id => id == Guid.Empty) || ids.Distinct().Count() != ids.Count)
            throw new ArgumentException("La selección no es válida.");
    }
    private static void ValidateRequest(BulkCriterionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Rows is null) throw new ArgumentException("La selección no es válida.");
        ValidateIds(request.Rows.Select(row => row.AssignmentId).ToArray());
        if (request.Rows.Any(row => row.Simulate || (row.RequestSend && (row.OperationId is null || row.OperationId == Guid.Empty)) ||
                (!row.RequestSend && row.OperationId is not null)) ||
            request.Rows.Where(row => row.RequestSend).Select(row => row.OperationId).Distinct().Count() != request.Rows.Count(row => row.RequestSend))
            throw new ArgumentException("La solicitud de envío no es válida.");
        if (request.CriterionKind == "minimumGrade" ? !ActivityResultValueRules.IsValidGrade(request.Value) :
            request.CriterionKind is not ("attendance" or "passFail") || request.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new ArgumentException("El criterio o su valor no son válidos.");
    }
    private static void ValidateKinds(BulkCriterionRequest request, Dictionary<Guid, ActivityResultDetail?> details)
    {
        if (details.Values.Any(detail => detail is { CanEdit: true } && detail.Criterion.Kind != request.CriterionKind))
            throw new ArgumentException("La selección contiene criterios incompatibles.");
    }
    private static bool Equal(JsonElement? left, JsonElement right) => left is { } value && JsonElement.DeepEquals(value, right);
}
