using System.Text.Json;
using Hub.Business.ActivityResults;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hub.Repositories.ActivityResults;

/// <summary>Calcula la elegibilidad y la evidencia visible desde datos autorizados del servidor.</summary>
public sealed class ActivitySendAvailability(HubDbContext db, ActivitySendPrincipalSourceResolver sources,
    IActivitySendSafetyPolicy safety, ISyncCapabilityStateReader capability) : IActivitySendAvailability
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<ActivitySendAvailabilityResult> EvaluateAsync(Guid assignmentId, ActivityResultValues values, CancellationToken token)
    {
        if (!db.Database.IsSqlServer() || db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("La elegibilidad requiere una transacción SQL autorizada.");
        var assignment = await db.ActivityAssignments.AsNoTracking().SingleOrDefaultAsync(item => item.Id == assignmentId, token);
        if (assignment is null) return new(false);
        var latest = await db.ActivitySendRequests.AsNoTracking().Where(item => item.AssignmentId == assignmentId)
            .OrderByDescending(item => item.AcceptedAtUtc).ThenByDescending(item => item.OperationId).FirstOrDefaultAsync(token);
        string? status = latest?.State == "failed_not_applied" ? "failed_not_applied" : latest?.State == "cancelled" ? "cancelled" : null;
        string? failure = latest?.State == "failed_not_applied" ? FailureCode(latest.FailureCode) : null;
        if (latest?.State is "queued" or "dispatching" or "unknown") return new(false, "unknown");
        if (latest is not null && latest.State is not ("confirmed" or "already_present" or "failed_not_applied" or "cancelled")) return new(false);
        PreparedSendField[] fields;
        try
        {
            var configuration = AssignmentResultConfiguration.Read(assignment.CriterionSnapshot, assignment.TemplateSnapshot);
            var principal = await sources.FindAsync(assignment, token);
            if (principal is null)
            {
                if (latest is not null && latest.State is not ("failed_not_applied" or "cancelled")) return new(false);
                if (assignment.Status != 0 || !safety.Enabled || !safety.HistoryVerified ||
                    !ActivityResultEvaluator.Evaluate(configuration, values, values).WouldComplete) return new(false, status, failure);
                var current = await capability.ReadLockedAsync(token);
                return new(current is SyncCapabilityState.ClosedWithoutConfirmations or SyncCapabilityState.SendingEnabled or SyncCapabilityState.ConfirmationsImported,
                    status, failure);
            }
            fields = SendFieldMapping.Prepare(configuration, values, principal).ToArray();
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or JsonException) { return new(false, status, failure); }
        var lastSuccess = await db.ActivitySendRequests.AsNoTracking().Where(item => item.AssignmentId == assignmentId &&
                (item.State == "confirmed" || item.State == "already_present"))
            .OrderByDescending(item => item.AcceptedAtUtc).ThenByDescending(item => item.OperationId).FirstOrDefaultAsync(token);
        if (lastSuccess is not null)
        {
            var evidence = await db.ActivitySendEvidence.AsNoTracking().SingleOrDefaultAsync(item => item.OperationId == lastSuccess.OperationId, token);
            if (ActivitySendEvidenceValidation.ReadFieldIds(lastSuccess, evidence) is null) return new(false);
            try
            {
                var previous = JsonSerializer.Deserialize<PreparedSendField[]>(lastSuccess.FrozenFields, JsonOptions);
                if (previous is null) return new(false);
                if (SendFieldMapping.Equivalent(previous, fields)) return new(false, lastSuccess.State);
                if (lastSuccess.State == "confirmed") status = "confirmed";
            }
            catch (JsonException) { return new(false); }
        }
        if (latest?.State == "failed_not_applied")
        {
            status = "failed_not_applied";
            failure = FailureCode(latest.FailureCode);
        }
        if (assignment.Status != 0 || !safety.Enabled || !safety.HistoryVerified)
            return new(false, status, failure);
        var state = await capability.ReadLockedAsync(token);
        return new(state is SyncCapabilityState.ClosedWithoutConfirmations or SyncCapabilityState.SendingEnabled or SyncCapabilityState.ConfirmationsImported,
            status, failure);
    }

    internal static string FailureCode(string? code) => code is "permission_denied" or "property_changed" ? code : "not_applied";
}
