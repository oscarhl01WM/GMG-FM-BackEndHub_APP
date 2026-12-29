using System.Data;
using System.Text.Json;
using Hub.Business.ActivityResults;
using Hub.Business.Authorization;
using Hub.Business.Identity;
using Hub.Business.RouteAssignments;
using Hub.Models.Identity;
using Hub.Models.Enums;
using Hub.Repositories.Persistence;
using Hub.Repositories.RouteAssignments;
using Microsoft.EntityFrameworkCore;

namespace Hub.Repositories.ActivityResults;

/// <summary>Consulta revisiones de notas con la autorización de cartera y cobertura bajo bloqueo.</summary>
public sealed class GradeHistoryQuery(HubDbContext db, IEnumerable<IAssignmentBusinessContextSource> sources,
    GradeHistoryAuthorization historyAuthorization, BusinessAuthorizationService authorization,
    ITransactionalSecurityEventWriter audit, IClock clock, IActivityResultSessionValidator sessions) : IGradeHistoryQuery
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<GradeHistoryQueryResult> FindAsync(Guid actorId, Guid assignmentId, int offset, int limit, CancellationToken token)
    {
        if (actorId == Guid.Empty || assignmentId == Guid.Empty || !ActivityResultPaging.IsValid(offset, limit))
            return new("invalid_input");
        if (!db.Database.IsSqlServer() || db.Database.CurrentTransaction is not null || db.ChangeTracker.HasChanges())
            throw new InvalidOperationException("La consulta requiere un contexto SQL limpio.");
        var studentId = await db.ActivityAssignments.AsNoTracking().Where(row => row.Id == assignmentId)
            .Select(row => (Guid?)row.StudentId).SingleOrDefaultAsync(token);
        if (studentId is null) return new("not_found");
        var providers = sources.ToArray();
        if (providers.Length != 1) return new("authorization_unavailable");
        var business = await providers[0].FindCurrentAsync(actorId, studentId.Value, token);
        if (business is null || business.StudentId != studentId || business.OwnerAccountId == Guid.Empty || string.IsNullOrWhiteSpace(business.Revision))
            return new("authorization_unavailable");
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);
        var actorExists = await SqlRouteAuthorizationLocks.AcquireAsync(db, actorId, [business], token);
        if (!await sessions.IsValidAsync(actorId, token)) return new("session_invalid");
        var originalOwner = business.OwnerAccountId;
        business = (await SqlRouteAuthorizationLocks.RevalidateOwnersAsync(db, [business], token))[0];
        var read = await authorization.EvaluateReadForTransactionAsync(new(actorId, ProtectedBusinessAction.Read,
            studentId, business.State, business.OwnerAccountId, null, "Student"), token);
        if (!read.Allowed || originalOwner != business.OwnerAccountId || !await historyAuthorization.CanReadAsync(actorId, business, token))
        {
            audit.Stage(new SecurityEvent(actorExists ? actorId : null, SecurityEventAction.BusinessReadDenied,
                SecurityEventOutcome.Denied, clock.UtcNow.ToUniversalTime())
            { TargetType = "Student", TargetId = studentId.Value.ToString("D"), AuthorizationBasis = AuthorizationBasis.Denied, Reason = "GradeHistoryDenied" });
            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            return new("permission_denied");
        }
        var assignment = await db.ActivityAssignments.AsNoTracking().SingleOrDefaultAsync(row => row.Id == assignmentId && row.StudentId == studentId, token);
        if (assignment is null) return new("not_found");
        var configuration = AssignmentResultConfiguration.Read(assignment.CriterionSnapshot, assignment.TemplateSnapshot);
        var records = await (from revision in db.ActivityResultRevisions.AsNoTracking()
            join result in db.ActivityResults.AsNoTracking() on revision.ResultId equals result.Id
            join actor in db.Accounts.AsNoTracking() on revision.ActorId equals actor.Id
            where result.AssignmentId == assignmentId
            orderby revision.CreatedAtUtc descending, revision.Id descending
            select new { Revision = revision, ActorLabel = actor.Email }).Skip(offset).Take(limit + 1).ToArrayAsync(token);
        var slice = ActivityResultPaging.Create(records, offset, limit);
        var items = slice.Items.Select(row => GradeHistoryProjection.Create(configuration, row.Revision.Id, row.Revision.ActorId,
            row.Revision.CreatedAtUtc, JsonSerializer.Deserialize<ActivityResultValues>(row.Revision.Values, JsonOptions)
                ?? throw new InvalidOperationException("La revisión no contiene valores válidos."), row.ActorLabel)).ToArray();
        if (!await historyAuthorization.CanReadAsync(actorId, business, token))
        {
            audit.Stage(new SecurityEvent(actorExists ? actorId : null, SecurityEventAction.BusinessReadDenied,
                SecurityEventOutcome.Denied, clock.UtcNow.ToUniversalTime())
            { TargetType = "Student", TargetId = studentId.Value.ToString("D"), AuthorizationBasis = AuthorizationBasis.Denied, Reason = "GradeHistoryDenied" });
            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            return new("permission_denied");
        }
        if (!await sessions.IsValidAsync(actorId, token)) return new("session_invalid");
        await transaction.CommitAsync(token);
        return new("ok", new(items, slice.Offset, slice.Limit, slice.HasMore));
    }
}