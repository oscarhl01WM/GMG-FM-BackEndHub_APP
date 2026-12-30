using System.Data;
using System.Text.Json;
using Hub.Business.ActivityResults;
using Hub.Business.Identity;
using Hub.Repositories.ActivityResults;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hub.Api.ActivityResults;

/// <summary>Revalida y marca despachos en SQL; nunca mantiene la transacción durante HTTP.</summary>
public sealed class SqlActivitySendDispatchStore(HubDbContext db, ISyncCapabilityStateReader capability,
    ActivitySendPrincipalSourceResolver sources, IActivitySendMappingApproval approval, IActivitySendSafetyPolicy safety, IClock clock) : IActivitySendDispatchStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<ActivitySendDispatchWork?> BeginAsync(Guid operationId, CancellationToken token)
    {
        if (!safety.Enabled || !safety.HistoryVerified) return null;
        var head = await FindHeadAsync(operationId, token);
        if (head is null) return null;
        await using var transaction = await BeginTransactionAsync(token);
        var locked = await LockAsync(operationId, head, token);
        if (locked is null || locked.Send.State != "queued") return null;
        if (locked.Capability != SyncCapabilityState.SendingEnabled || !safety.Enabled || !safety.HistoryVerified) return null;
        var fields = ReadFields(locked.Send.FrozenFields);
        var valid = locked.Student is not null && locked.Assignment is not null && locked.Result is not null &&
            locked.Student.Id == locked.Send.StudentId && locked.Assignment.StudentId == locked.Student.Id &&
            locked.Assignment.Status == 0 && locked.Student.HubspotDealId == locked.Send.BusinessCrmId && fields is not null;
        if (valid) valid = await HoldsResourcesAsync(locked, fields!, token);
        var mappingChanged = false;
        if (valid)
        {
            var principal = await sources.FindAsync(locked.Assignment!, token);
            try
            {
                var configuration = AssignmentResultConfiguration.Read(locked.Assignment!.CriterionSnapshot, locked.Assignment.TemplateSnapshot);
                var values = JsonSerializer.Deserialize<ActivityResultValues>(locked.Result!.Values, JsonOptions);
                valid = values is not null && SendFieldMapping.Equivalent(fields!, SendFieldMapping.Prepare(configuration, values, principal)) &&
                    await approval.IsApprovedAsync(locked.Assignment.TypeId, fields!, token);
                mappingChanged = !valid;
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or JsonException) { valid = false; mappingChanged = true; }
        }
        if (!valid)
        {
            locked.Send.State = "failed_not_applied";
            locked.Send.FailureCode = mappingChanged ? "property_changed" : "send_not_ready";
            locked.Send.UpdatedAtUtc = clock.UtcNow.ToUniversalTime();
            await ReleaseAsync(locked, token);
            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            return null;
        }
        locked.Send.State = "dispatching";
        locked.Send.UpdatedAtUtc = clock.UtcNow.ToUniversalTime();
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        var work = new ActivitySendDispatchWork(locked.Send.OperationId, locked.Send.BusinessCrmId,
            fields!.Select(field => new HubSpotWriteField(field.InternalName, field.PropertyType, field.Value.Clone())).ToArray());
        db.ChangeTracker.Clear();
        return work;
    }

    public async Task CompleteAsync(Guid operationId, HubSpotWriteResult result, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(result);
        var head = await FindHeadAsync(operationId, token) ?? throw new InvalidOperationException("El despacho no está disponible.");
        await using var transaction = await BeginTransactionAsync(token);
        var locked = await LockAsync(operationId, head, token) ?? throw new InvalidOperationException("El despacho no está disponible.");
        if (locked.Send.State is not ("dispatching" or "unknown")) throw new InvalidOperationException("El despacho ya no está activo.");
        var fields = ReadFields(locked.Send.FrozenFields);
        var status = result.Status;
        var changed = result.ChangedProperties ?? [];
        if (fields is null || result.ChangedProperties is null || !Enum.IsDefined(status)) status = HubSpotWriteStatus.Unknown;
        if (fields is not null && !await HoldsResourcesAsync(locked, fields, token)) status = HubSpotWriteStatus.Unknown;
        if (status == HubSpotWriteStatus.Confirmed && (changed.Count == 0 ||
            changed.Distinct(StringComparer.Ordinal).Count() != changed.Count ||
            changed.Any(name => fields!.All(field => field.InternalName != name)))) status = HubSpotWriteStatus.Unknown;
        if (status == HubSpotWriteStatus.AlreadyPresent && (changed.Count != 0 ||
            fields!.Any(field => field.PropertyType != "multiSelect"))) status = HubSpotWriteStatus.Unknown;
        var now = clock.UtcNow.ToUniversalTime();
        locked.Send.UpdatedAtUtc = now;
        if (status == HubSpotWriteStatus.Unknown)
        {
            locked.Send.State = "unknown";
        }
        else
        {
            locked.Send.State = status switch
            {
                HubSpotWriteStatus.Confirmed => "confirmed",
                HubSpotWriteStatus.AlreadyPresent => "already_present",
                _ => "failed_not_applied"
            };
            locked.Send.FailureCode = status == HubSpotWriteStatus.PermissionDenied ? "permission_denied" :
                status == HubSpotWriteStatus.PropertyChanged ? "property_changed" :
                status == HubSpotWriteStatus.NotApplied ? "not_applied" : null;
            if (status is HubSpotWriteStatus.Confirmed or HubSpotWriteStatus.AlreadyPresent)
            {
                var recorded = fields!.Where(field => field.FieldId.HasValue &&
                    (status == HubSpotWriteStatus.AlreadyPresent || changed.Contains(field.InternalName, StringComparer.Ordinal)))
                    .Select(field => field.FieldId!.Value).ToArray();
                db.ActivitySendEvidence.Add(new ActivitySendEvidenceRow
                {
                    OperationId = locked.Send.OperationId, AssignmentId = locked.Send.AssignmentId,
                    ResultVersion = locked.Send.ResultVersion, Kind = locked.Send.State,
                    FieldIdsJson = JsonSerializer.Serialize(recorded, JsonOptions), RecordedAtUtc = now
                });
            }
            await ReleaseAsync(locked, token);
        }
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
    }

    /// <summary>Una demora prolongada conserva la barrera y nunca vuelve a poner la operación en cola.</summary>
    public async Task MarkUncertainIfStaleAsync(Guid operationId, DateTimeOffset cutoff, CancellationToken token)
    {
        var head = await FindHeadAsync(operationId, token);
        if (head is null) return;
        await using var transaction = await BeginTransactionAsync(token);
        var locked = await LockAsync(operationId, head, token);
        if (locked is null || locked.Send.State != "dispatching" || locked.Send.UpdatedAtUtc > cutoff) return;
        locked.Send.State = "unknown";
        locked.Send.UpdatedAtUtc = clock.UtcNow.ToUniversalTime();
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
    }

    private async Task<Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction> BeginTransactionAsync(CancellationToken token)
    {
        if (!db.Database.IsSqlServer() || db.Database.CurrentTransaction is not null || db.ChangeTracker.HasChanges())
            throw new InvalidOperationException("El despacho requiere un contexto SQL limpio.");
        return await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
    }

    private sealed record Locked(ActivitySendRequestRow Send, ActivitySendAssignmentBarrierRow Barrier,
        Hub.Models.Students.StudentRecord? Student, ActivityAssignmentRow? Assignment, ActivityResultRow? Result, SyncCapabilityState Capability);
    private sealed record SendHead(Guid StudentId, Guid AssignmentId);

    private Task<SendHead?> FindHeadAsync(Guid operationId, CancellationToken token) =>
        db.ActivitySendRequests.AsNoTracking().Where(item => item.OperationId == operationId)
            .Select(item => new SendHead(item.StudentId, item.AssignmentId)).SingleOrDefaultAsync(token);

    private async Task<Locked?> LockAsync(Guid operationId, SendHead head, CancellationToken token)
    {
        var student = await db.Students.FromSqlInterpolated($"SELECT * FROM [STUDENT] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {head.StudentId}")
            .AsNoTracking().SingleOrDefaultAsync(token);
        var assignment = await db.ActivityAssignments.FromSqlInterpolated($"SELECT * FROM [ACTIVITY_ASSIGNMENT] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {head.AssignmentId}")
            .AsNoTracking().SingleOrDefaultAsync(token);
        var result = await db.ActivityResults.FromSqlInterpolated($"SELECT * FROM [ACTIVITY_RESULT] WITH (UPDLOCK, HOLDLOCK) WHERE [AssignmentId] = {head.AssignmentId}")
            .AsNoTracking().SingleOrDefaultAsync(token);
        var current = await capability.ReadLockedAsync(token);
        var barrier = await db.ActivitySendAssignmentBarriers.FromSqlInterpolated($"SELECT * FROM [ACTIVITY_SEND_ASSIGNMENT_BARRIER] WITH (UPDLOCK, HOLDLOCK) WHERE [AssignmentId] = {head.AssignmentId}")
            .SingleOrDefaultAsync(token);
        var send = await db.ActivitySendRequests.FromSqlInterpolated($"SELECT * FROM [ACTIVITY_SEND_REQUEST] WITH (UPDLOCK, HOLDLOCK) WHERE [OperationId] = {operationId}")
            .SingleOrDefaultAsync(token);
        if (send is null || send.AssignmentId != head.AssignmentId || send.StudentId != head.StudentId)
            throw new InvalidOperationException("La barrera de envío no es verificable.");
        if (barrier is null && send.State is ("confirmed" or "already_present" or "failed_not_applied" or "cancelled")) return null;
        if (barrier is null || barrier.OperationId != operationId) throw new InvalidOperationException("La barrera de envío no es verificable.");
        var active = await db.ActivitySendRequests.AsNoTracking().Where(item => item.AssignmentId == head.AssignmentId &&
                (item.State == "queued" || item.State == "dispatching" || item.State == "unknown"))
            .Select(item => item.OperationId).ToArrayAsync(token);
        if (active.Length != 1 || active[0] != operationId) throw new InvalidOperationException("La operación activa no es verificable.");
        return new(send, barrier, student, assignment, result, current);
    }

    private async Task ReleaseAsync(Locked locked, CancellationToken token)
    {
        var resources = await db.ActivitySendResourceBarriers.Where(item => item.OperationId == locked.Send.OperationId).ToListAsync(token);
        db.ActivitySendResourceBarriers.RemoveRange(resources);
        db.ActivitySendAssignmentBarriers.Remove(locked.Barrier);
    }

    private async Task<bool> HoldsResourcesAsync(Locked locked, IReadOnlyList<PreparedSendField> fields, CancellationToken token)
    {
        var expected = fields.Select(field => Convert.ToHexString(ActivitySendRequestStore.ResourceKey(locked.Send.BusinessCrmId, field.InternalName)))
            .ToHashSet(StringComparer.Ordinal);
        var stored = await db.ActivitySendResourceBarriers.AsNoTracking().Where(item => item.OperationId == locked.Send.OperationId)
            .Select(item => item.ResourceKey).ToListAsync(token);
        return stored.Count == expected.Count && stored.Select(Convert.ToHexString).ToHashSet(StringComparer.Ordinal).SetEquals(expected);
    }

    private static PreparedSendField[]? ReadFields(string json)
    {
        try
        {
            var fields = JsonSerializer.Deserialize<PreparedSendField[]>(json, JsonOptions);
            return fields is { Length: > 0 } && fields.All(field => field is not null && !string.IsNullOrWhiteSpace(field.InternalName)) ? fields : null;
        }
        catch (JsonException) { return null; }
    }

}
