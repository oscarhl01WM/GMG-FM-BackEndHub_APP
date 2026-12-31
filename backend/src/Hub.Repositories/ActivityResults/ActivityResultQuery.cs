using System.Data;
using System.Text.Json;
using Hub.Business.ActivityResults;
using Hub.Business.Authorization;
using Hub.Business.Identity;
using Hub.Business.RouteAssignments;
using Hub.Models.Enums;
using Hub.Models.Identity;
using Hub.Models.RouteAssignments;
using Hub.Repositories.Persistence;
using Hub.Repositories.RouteAssignments;
using Microsoft.EntityFrameworkCore;

namespace Hub.Repositories.ActivityResults;

/// <summary>Consulta o preevalúa resultados bajo autorización, versión y evidencia confiable.</summary>
public sealed class ActivityResultQuery(HubDbContext db, IEnumerable<IAssignmentBusinessContextSource> sources,
    BusinessAuthorizationService authorization, ITransactionalSecurityEventWriter audit, ISyncEvidenceReader evidenceReader,
    IClock clock, IActivityResultSessionValidator sessions, IActivitySendAvailability? sendAvailability = null) : IActivityResultQuery
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public Task<ActivityResultQueryResult> FindAsync(Guid actorId, Guid assignmentId, CancellationToken token) =>
        ExecuteAsync(actorId, assignmentId, null, null, token);

    public Task<ActivityResultQueryResult> EvaluateAsync(Guid actorId, Guid assignmentId, ActivityResultProposal proposal, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        return ExecuteAsync(actorId, assignmentId, proposal, null, token);
    }

    public Task<ActivityResultQueryResult> FindSendOperationAsync(Guid actorId, Guid assignmentId, Guid operationId, CancellationToken token) =>
        operationId == Guid.Empty ? Task.FromResult(new ActivityResultQueryResult("invalid_input")) :
            ExecuteAsync(actorId, assignmentId, null, operationId, token);

    private async Task<ActivityResultQueryResult> ExecuteAsync(Guid actorId, Guid assignmentId, ActivityResultProposal? proposal, Guid? operationId, CancellationToken token)
    {
        if (actorId == Guid.Empty || assignmentId == Guid.Empty || (proposal is not null && proposal.Values is null)) return new("invalid_input");
        if (!db.Database.IsSqlServer() || db.Database.CurrentTransaction is not null || db.ChangeTracker.HasChanges())
            throw new InvalidOperationException("La consulta requiere un contexto SQL limpio.");
        var studentId = await db.ActivityAssignments.AsNoTracking().Where(row => row.Id == assignmentId)
            .Select(row => (Guid?)row.StudentId).SingleOrDefaultAsync(token);
        if (studentId is null) return new("not_found");
        var providers = sources.ToArray();
        if (providers.Length != 1) return new("authorization_unavailable");
        var business = await providers[0].FindCurrentAsync(actorId, studentId.Value, token);
        if (business is null || business.StudentId != studentId || business.OwnerAccountId == Guid.Empty ||
            business.State == BusinessLifecycleState.Unknown || string.IsNullOrWhiteSpace(business.Revision)) return new("authorization_unavailable");
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);
        var actorExists = await SqlRouteAuthorizationLocks.AcquireAsync(db, actorId, [business], token);
        if (!await sessions.IsValidAsync(actorId, token)) return new("session_invalid");
        var originalOwner = business.OwnerAccountId;
        business = (await SqlRouteAuthorizationLocks.RevalidateOwnersAsync(db, [business], token))[0];
        var read = await authorization.EvaluateReadForTransactionAsync(new(actorId, ProtectedBusinessAction.Read,
            studentId, business.State, business.OwnerAccountId, null, "Student"), token);
        if (!read.Allowed)
        {
            audit.Stage(new SecurityEvent(actorExists ? actorId : null, SecurityEventAction.BusinessReadDenied,
                SecurityEventOutcome.Denied, clock.UtcNow.ToUniversalTime())
            { TargetType = "Student", TargetId = studentId.Value.ToString("D"), AuthorizationBasis = read.AuthorizationBasis, Reason = read.ReasonCode.ToString() });
            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            return new("permission_denied");
        }
        var mutation = await authorization.EvaluateForTransactionAsync(new(actorId, ProtectedBusinessAction.Mutate,
            studentId, business.State, business.OwnerAccountId, null, "Student"), token);
        var student = await db.Students.FromSqlInterpolated(
            $"SELECT * FROM [STUDENT] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {studentId.Value}").AsNoTracking().SingleOrDefaultAsync(token);
        if (student is null) return new("not_found");
        var assignment = await db.ActivityAssignments.FromSqlInterpolated(
            $"SELECT * FROM [ACTIVITY_ASSIGNMENT] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {assignmentId}").AsNoTracking().SingleOrDefaultAsync(token);
        if (assignment is null || assignment.StudentId != studentId) return new("not_found");
        var active = assignment.Status == (int)ActivityAssignmentStatus.Active;
        var canEdit = active && mutation.Allowed && originalOwner == business.OwnerAccountId;
        if (proposal is not null && !canEdit)
        {
            if (!active) return new("assignment_retired");
            audit.Stage(new SecurityEvent(actorExists ? actorId : null, SecurityEventAction.BusinessMutationDecision,
                SecurityEventOutcome.Denied, clock.UtcNow.ToUniversalTime())
            { TargetType = "Student", TargetId = studentId.Value.ToString("D"), AuthorizationBasis = AuthorizationBasis.Denied,
              Reason = mutation.ReasonCode.ToString() });
            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            return new("permission_denied");
        }
        var configuration = AssignmentResultConfiguration.Read(assignment.CriterionSnapshot, assignment.TemplateSnapshot);
        var result = await db.ActivityResults.FromSqlInterpolated(
            $"SELECT * FROM [ACTIVITY_RESULT] WITH (UPDLOCK, HOLDLOCK) WHERE [AssignmentId] = {assignmentId}").AsNoTracking().SingleOrDefaultAsync(token);
        if (proposal is not null && !ActivityResultWriteGuards.VersionMatches(proposal.Version, result?.Version))
            return new("result_version_conflict");
        var previous = result is null ? ActivityResultValueFactory.Empty(configuration) :
            JsonSerializer.Deserialize<ActivityResultValues>(result.Values, JsonOptions) ?? throw new InvalidOperationException("Resultado persistido inválido.");
        var evidence = await evidenceReader.ReadAsync(assignmentId, token);
        if (evidence.Status == SyncEvidenceStatus.Unavailable || (result is null && (evidence.Status == SyncEvidenceStatus.Confirmed || evidence.HasTemporaryProtection)))
            return new("evidence_unavailable");
        if (operationId is { } requestedOperation)
        {
            var operation = await db.ActivitySendRequests.AsNoTracking().SingleOrDefaultAsync(item =>
                item.OperationId == requestedOperation && item.AssignmentId == assignmentId, token);
            if (operation is null) return new("not_found");
            if (operation.State is "confirmed" or "already_present")
            {
                var operationEvidence = await db.ActivitySendEvidence.AsNoTracking().SingleOrDefaultAsync(item => item.OperationId == operation.OperationId, token);
                if (ActivitySendEvidenceValidation.ReadFieldIds(operation, operationEvidence) is null) return new("evidence_unavailable");
            }
            if (operation.State is not ("queued" or "dispatching" or "confirmed" or "already_present" or "failed_not_applied" or "unknown" or "cancelled"))
                return new("evidence_unavailable");
            var failure = operation.State == "failed_not_applied" ? ActivitySendAvailability.FailureCode(operation.FailureCode) : null;
            if (!await sessions.IsValidAsync(actorId, token)) return new("session_invalid");
            await transaction.CommitAsync(token);
            return new("ok", Operation: new(operation.OperationId, operation.State, operation.ResultVersion.ToString("D"), failure, operation.ActorId == actorId));
        }
        ActivityResultEvaluation evaluation;
        try { evaluation = ActivityResultEvaluationService.Evaluate(assignmentId, configuration, previous,
            proposal?.Values ?? previous, evidence, proposal?.CorrectionConfirmed ?? false, proposal is null); }
        catch (ActivityResultPhoneException error) { return new("invalid_phone", FieldId: error.FieldId); }
        catch (ArgumentException) { return new("invalid_input"); }
        catch (ActivityResultWriteException error) { return new(error.Code); }
        var availability = new ActivitySendAvailabilityResult(false);
        if (!evidence.HasTemporaryProtection && sendAvailability is not null)
        {
            try { availability = await sendAvailability.EvaluateAsync(assignmentId, proposal?.Values ?? previous, token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception) { availability = new(false); }
        }
        var canRequestSend = canEdit && evaluation.WouldComplete && availability.CanRequestSend;
        evaluation = evaluation with { CanRequestSend = canRequestSend };
        if (proposal is not null)
        {
            if (!await sessions.IsValidAsync(actorId, token)) return new("session_invalid");
            await transaction.CommitAsync(token);
            return new("ok", Evaluation: evaluation, ContentAlreadySynced: availability.ContentAlreadySynced);
        }
        var activityName = await db.CatalogActivities.AsNoTracking().Where(row => row.Id == assignment.ActivityId)
            .Select(row => row.Name).SingleAsync(token);
        var sync = evidence.Evidence;
        var detail = new ActivityResultDetail(assignment.Id, studentId.Value, assignment.ActivityId, activityName,
            configuration.Criterion, configuration.Template, previous, evaluation,
            result?.Version.ToString("D") ?? ActivityResultWriteGuards.AbsentVersion, canEdit,
            sync is not null, sync?.ConfirmedAt, sync?.SentFieldIds ?? [])
        {
            HasTemporarySendProtection = evidence.HasTemporaryProtection,
            TemporarySendState = evidence.TemporarySendState,
            PendingProtectedFieldIds = evidence.TemporaryProtectedFieldIds,
            CanRequestSend = canRequestSend,
            SyncStatus = evidence.HasTemporaryProtection ? evidence.TemporarySendState == "unknown" ? "unknown" : "pending" :
                availability.VerifiedStatus ?? (sync is null ? "not_requested" : "confirmed"),
            SendFailureCode = availability.FailureCode
        };
        if (!await sessions.IsValidAsync(actorId, token)) return new("session_invalid");
        await transaction.CommitAsync(token);
        return new("ok", detail);
    }
}
