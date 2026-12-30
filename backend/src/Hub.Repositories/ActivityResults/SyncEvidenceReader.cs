using System.Text.Json;
using Hub.Business.ActivityResults;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hub.Repositories.ActivityResults;

/// <summary>Lee confirmaciones y protección temporal bajo la transacción autorizada.</summary>
public sealed class SyncEvidenceReader(HubDbContext db, ISyncCapabilityStateReader capability, IActivitySendSafetyPolicy safety) : ISyncEvidenceReader
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<SyncEvidenceReadResult> ReadAsync(Guid assignmentId, CancellationToken token)
    {
        if (assignmentId == Guid.Empty) throw new ArgumentException("La asignación es obligatoria.", nameof(assignmentId));
        if (!db.Database.IsSqlServer() || db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("La evidencia requiere una transacción SQL autorizada.");
        var state = await capability.ReadLockedAsync(token);
        if (state is not (SyncCapabilityState.ClosedWithoutConfirmations or SyncCapabilityState.SendingEnabled or SyncCapabilityState.ConfirmationsImported))
            return SyncEvidenceReadResult.Unavailable();
        if (state != SyncCapabilityState.ClosedWithoutConfirmations && !safety.HistoryVerified)
            return SyncEvidenceReadResult.Unavailable();
        var evidence = await (from item in db.ActivitySendEvidence.AsNoTracking()
                              join request in db.ActivitySendRequests.AsNoTracking() on item.OperationId equals request.OperationId
                              where item.AssignmentId == assignmentId && item.Kind == "confirmed"
                              orderby item.RecordedAtUtc
                              select new { Evidence = item, Request = request }).ToListAsync(token);
        var evidenceCount = await db.ActivitySendEvidence.AsNoTracking().CountAsync(item => item.AssignmentId == assignmentId && item.Kind == "confirmed", token);
        if (evidence.Count != evidenceCount) return SyncEvidenceReadResult.Unavailable();
        var barrier = await db.ActivitySendAssignmentBarriers.FromSqlInterpolated(
            $"SELECT * FROM [ACTIVITY_SEND_ASSIGNMENT_BARRIER] WITH (UPDLOCK, HOLDLOCK) WHERE [AssignmentId] = {assignmentId}")
            .AsNoTracking().SingleOrDefaultAsync(token);
        var activeOperations = await db.ActivitySendRequests.AsNoTracking().Where(item => item.AssignmentId == assignmentId &&
                (item.State == "queued" || item.State == "dispatching" || item.State == "unknown"))
            .Select(item => item.OperationId).ToArrayAsync(token);
        if (!BarriersMatch(barrier?.OperationId, activeOperations)) return SyncEvidenceReadResult.Unavailable();
        try
        {
            var fieldIds = new HashSet<Guid>();
            foreach (var item in evidence)
            {
                var ids = ActivitySendEvidenceValidation.ReadFieldIds(item.Request, item.Evidence);
                if (ids is null) return SyncEvidenceReadResult.Unavailable();
                fieldIds.UnionWith(ids);
            }
            // Una fila cerrada recreada no es prueba suficiente si hay evidencia previa.
            if (state == SyncCapabilityState.ClosedWithoutConfirmations && evidence.Count > 0 && !safety.HistoryVerified)
                return SyncEvidenceReadResult.Unavailable();
            var result = evidence.Count == 0 ? SyncEvidenceReadResult.AuthoritativeAbsent() :
                SyncEvidenceReadResult.Confirmed(new SyncEvidence(assignmentId, true, fieldIds.ToArray(), evidence[^1].Evidence.RecordedAtUtc));
            if (barrier is null) return result;
            if (state == SyncCapabilityState.ClosedWithoutConfirmations) return SyncEvidenceReadResult.Unavailable();
            var send = await db.ActivitySendRequests.FromSqlInterpolated(
                $"SELECT * FROM [ACTIVITY_SEND_REQUEST] WITH (UPDLOCK, HOLDLOCK) WHERE [OperationId] = {barrier.OperationId}")
                .AsNoTracking().SingleOrDefaultAsync(token);
            if (send is null || send.AssignmentId != assignmentId || send.State is not ("queued" or "dispatching" or "unknown"))
                return SyncEvidenceReadResult.Unavailable();
            var fields = JsonSerializer.Deserialize<PreparedSendField[]>(send.FrozenFields, JsonOptions);
            if (fields is null || fields.Any(field => field is null) || fields.Count(field => field.FieldId is null) != 1)
                return SyncEvidenceReadResult.Unavailable();
            var protectedIds = fields.Where(field => field.FieldId.HasValue).Select(field => field.FieldId!.Value).ToArray();
            if (protectedIds.Any(id => id == Guid.Empty) || protectedIds.Distinct().Count() != protectedIds.Length)
                return SyncEvidenceReadResult.Unavailable();
            return result.WithTemporaryProtection(protectedIds, send.State);
        }
        catch (JsonException) { return SyncEvidenceReadResult.Unavailable(); }
    }

    public static bool BarriersMatch(Guid? barrierOperationId, IReadOnlyCollection<Guid> activeOperations) =>
        barrierOperationId is null ? activeOperations.Count == 0 :
            barrierOperationId != Guid.Empty && activeOperations.Count == 1 && activeOperations.Single() == barrierOperationId;
}
