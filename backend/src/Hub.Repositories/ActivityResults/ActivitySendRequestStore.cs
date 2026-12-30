using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hub.Business.ActivityResults;
using Hub.Business.Identity;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hub.Repositories.ActivityResults;

/// <summary>Fuente institucional de aprobación, independiente de los datos enviados por el cliente.</summary>
public interface IActivitySendMappingApproval
{
    Task<bool> IsApprovedAsync(Guid activityTypeId, IReadOnlyList<PreparedSendField> fields, CancellationToken token);
}

/// <summary>Prepara solicitud, resultado y barreras en la transacción autorizada del negocio.</summary>
public sealed class ActivitySendRequestStore(HubDbContext db, ActivitySendDestinationResolver destinations,
    ActivitySendPrincipalSourceResolver sources, IActivityResultRepository results, ISyncEvidenceReader evidence,
    IActivitySendMappingApproval approval, IActivitySendSafetyPolicy safety, IClock clock) : IActivitySendRequestStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public Task<Guid?> FindStudentIdAsync(Guid assignmentId, CancellationToken token) =>
        db.ActivityAssignments.AsNoTracking().Where(item => item.Id == assignmentId).Select(item => (Guid?)item.StudentId).SingleOrDefaultAsync(token);

    public async Task<ActivitySendAccepted> StageAsync(ActivitySendWrite request, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!db.Database.IsSqlServer() || db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("La solicitud de envío requiere una transacción SQL autorizada.");
        var destination = await destinations.FindLockedAsync(request.StudentId, request.AssignmentId, token);
        if (destination is null || destination.StudentId != request.StudentId) throw new ActivityResultWriteException("not_found");
        var assignment = await db.ActivityAssignments.AsNoTracking().SingleAsync(item => item.Id == request.AssignmentId, token);
        await AcquireLockAsync($"SEG04:operation:{request.Proposal.OperationId:D}", token);
        var fingerprint = Fingerprint(request);
        var existing = await db.ActivitySendRequests.FromSqlInterpolated(
            $"SELECT * FROM [ACTIVITY_SEND_REQUEST] WITH (UPDLOCK, HOLDLOCK) WHERE [OperationId] = {request.Proposal.OperationId}")
            .AsNoTracking().SingleOrDefaultAsync(token);
        if (existing is not null)
        {
            if (existing.ActorId != request.ActorId || existing.AssignmentId != request.AssignmentId ||
                !CryptographicOperations.FixedTimeEquals(existing.RequestFingerprint, fingerprint))
                throw new ActivityResultWriteException("send_operation_conflict");
            return new(existing.OperationId, existing.State, existing.ResultVersion.ToString("D"));
        }
        if (!safety.Enabled || !safety.HistoryVerified) throw new ActivityResultWriteException("send_unavailable");
        var currentBarrier = await db.ActivitySendAssignmentBarriers.FromSqlInterpolated(
            $"SELECT * FROM [ACTIVITY_SEND_ASSIGNMENT_BARRIER] WITH (UPDLOCK, HOLDLOCK) WHERE [AssignmentId] = {assignment.Id}")
            .AsNoTracking().SingleOrDefaultAsync(token);
        if (currentBarrier is not null) throw new ActivityResultWriteException("send_in_progress");

        var configuration = AssignmentResultConfiguration.Read(assignment.CriterionSnapshot, assignment.TemplateSnapshot);
        var principal = await sources.FindAsync(assignment, token);
        if (principal is null) throw new ActivityResultWriteException("mapping_changed");
        ActivityResultValues values;
        Guid resultVersion;
        if (request.Proposal.Mode == "saveAndSend")
        {
            var saved = await results.StageAsync(new(request.StudentId, request.AssignmentId, request.ActorId,
                request.Proposal.Version, request.Proposal.Values!, request.Proposal.CorrectionConfirmed), token);
            if (!saved.Evaluation.WouldComplete || !Guid.TryParse(saved.Version, out resultVersion))
                throw new ActivityResultWriteException("send_not_ready");
            values = request.Proposal.Values!;
        }
        else
        {
            var result = await db.ActivityResults.FromSqlInterpolated(
                $"SELECT * FROM [ACTIVITY_RESULT] WITH (UPDLOCK, HOLDLOCK) WHERE [AssignmentId] = {assignment.Id}")
                .AsNoTracking().SingleOrDefaultAsync(token);
            if (result is null || !ActivityResultWriteGuards.VersionMatches(request.Proposal.Version, result.Version))
                throw new ActivityResultWriteException("result_version_conflict");
            var read = await evidence.ReadAsync(assignment.Id, token);
            if (read.Status == SyncEvidenceStatus.Unavailable || read.HasTemporaryProtection)
                throw new ActivityResultWriteException("evidence_unavailable");
            values = JsonSerializer.Deserialize<ActivityResultValues>(result.Values, JsonOptions) ?? throw new InvalidOperationException("Resultado inválido.");
            resultVersion = result.Version;
        }
        IReadOnlyList<PreparedSendField> fields;
        try { fields = SendFieldMapping.Prepare(configuration, values, principal); }
        catch (ArgumentException) { throw new ActivityResultWriteException("send_not_ready"); }
        if (!await approval.IsApprovedAsync(assignment.TypeId, fields, token)) throw new ActivityResultWriteException("mapping_changed");
        var lastSuccess = await db.ActivitySendRequests.AsNoTracking().Where(item => item.AssignmentId == assignment.Id &&
                (item.State == "confirmed" || item.State == "already_present"))
            .OrderByDescending(item => item.AcceptedAtUtc).ThenByDescending(item => item.OperationId).FirstOrDefaultAsync(token);
        if (lastSuccess is not null)
        {
            var oldEvidence = await db.ActivitySendEvidence.AsNoTracking().SingleOrDefaultAsync(item => item.OperationId == lastSuccess.OperationId, token);
            if (ActivitySendEvidenceValidation.ReadFieldIds(lastSuccess, oldEvidence) is null) throw new ActivityResultWriteException("evidence_unavailable");
            try
            {
                var previous = JsonSerializer.Deserialize<PreparedSendField[]>(lastSuccess.FrozenFields, JsonOptions);
                if (previous is null) throw new ActivityResultWriteException("evidence_unavailable");
                if (SendFieldMapping.Equivalent(previous, fields)) throw new ActivityResultWriteException("send_already_recorded");
            }
            catch (JsonException) { throw new ActivityResultWriteException("evidence_unavailable"); }
        }

        const int singleton = 1;
        var capability = await db.SyncCapabilityStates.FromSqlInterpolated(
            $"SELECT * FROM [ACTIVITY_SYNC_CAPABILITY] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {singleton}")
            .SingleOrDefaultAsync(token);
        if (capability is null || capability.State is not (1 or 2 or 3)) throw new ActivityResultWriteException("evidence_unavailable");
        capability.State = (int)SyncCapabilityState.SendingEnabled;

        var keys = fields.Select(field => ResourceKey(destination.BusinessCrmId, field.InternalName))
            .OrderBy(Convert.ToHexString, StringComparer.Ordinal).ToArray();
        foreach (var key in keys)
        {
            await AcquireLockAsync($"SEG04:resource:{Convert.ToHexString(key)}", token);
            var held = await db.ActivitySendResourceBarriers.FromSqlInterpolated(
                $"SELECT * FROM [ACTIVITY_SEND_RESOURCE_BARRIER] WITH (UPDLOCK, HOLDLOCK) WHERE [ResourceKey] = {key}")
                .AsNoTracking().SingleOrDefaultAsync(token);
            if (held is not null) throw new ActivityResultWriteException("send_resource_busy");
        }
        var lastAccepted = await db.ActivitySendRequests.AsNoTracking().Where(item => item.AssignmentId == assignment.Id)
            .Select(item => (DateTimeOffset?)item.AcceptedAtUtc).MaxAsync(token);
        var now = NextAcceptedAt(clock.UtcNow, lastAccepted);
        db.ActivitySendRequests.Add(new ActivitySendRequestRow
        {
            OperationId = request.Proposal.OperationId, AssignmentId = assignment.Id, StudentId = destination.StudentId,
            ActorId = request.ActorId, BusinessCrmId = destination.BusinessCrmId, ResultVersion = resultVersion,
            FrozenFields = JsonSerializer.Serialize(fields, JsonOptions), RequestFingerprint = fingerprint,
            State = "queued", AcceptedAtUtc = now, UpdatedAtUtc = now
        });
        db.ActivitySendAssignmentBarriers.Add(new ActivitySendAssignmentBarrierRow { AssignmentId = assignment.Id, OperationId = request.Proposal.OperationId });
        foreach (var key in keys) db.ActivitySendResourceBarriers.Add(new ActivitySendResourceBarrierRow { ResourceKey = key, OperationId = request.Proposal.OperationId });
        return new(request.Proposal.OperationId, "queued", resultVersion.ToString("D"));
    }

    private async Task AcquireLockAsync(string resource, CancellationToken token) => await db.Database.ExecuteSqlInterpolatedAsync($"""
        DECLARE @result int;
        EXEC @result = sys.sp_getapplock @Resource={resource}, @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=-1;
        IF @result < 0 THROW 51000, 'No se obtuvo el bloqueo de envío.', 1;
        """, token);

    public static byte[] Fingerprint(ActivitySendWrite request) => SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
        new { request.ActorId, request.StudentId, request.AssignmentId, request.Proposal }, JsonOptions));

    /// <summary>Las solicitudes de una asignación se ordenan bajo su bloqueo aun si el reloj repite un instante.</summary>
    public static DateTimeOffset NextAcceptedAt(DateTimeOffset now, DateTimeOffset? previous)
    {
        var utc = now.ToUniversalTime();
        return previous is { } last && utc <= last ? last.ToUniversalTime().AddTicks(1) : utc;
    }

    public static byte[] ResourceKey(string businessCrmId, string internalName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(businessCrmId);
        ArgumentException.ThrowIfNullOrWhiteSpace(internalName);
        return SHA256.HashData(Encoding.UTF8.GetBytes($"{businessCrmId.Length}:{businessCrmId}{internalName.ToUpperInvariant()}"));
    }
}
