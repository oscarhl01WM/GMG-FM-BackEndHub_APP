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

/// <summary>Lee las revisiones de calificaciones de un negocio bajo la misma autorización del historial individual.</summary>
public sealed class StudentGradeRevisionsQuery(HubDbContext db, IEnumerable<IAssignmentBusinessContextSource> sources,
    GradeHistoryAuthorization historyAuthorization, BusinessAuthorizationService authorization,
    ITransactionalSecurityEventWriter audit, IClock clock, IActivityResultSessionValidator sessions) : IStudentGradeRevisionsQuery
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<StudentGradeRevisionsResult> FindAsync(Guid actorId, Guid studentId, CancellationToken cancellationToken)
    {
        if (actorId == Guid.Empty || studentId == Guid.Empty) return new("invalid_input");
        var providers = sources.ToArray();
        if (providers.Length != 1) return new("authorization_unavailable");
        var business = await providers[0].FindCurrentAsync(actorId, studentId, cancellationToken);
        if (business is null || business.StudentId != studentId || business.OwnerAccountId == Guid.Empty || string.IsNullOrWhiteSpace(business.Revision))
            return new("authorization_unavailable");
        if (!db.Database.IsSqlServer() || db.Database.CurrentTransaction is not null || db.ChangeTracker.HasChanges())
            throw new InvalidOperationException("La consulta requiere un contexto SQL limpio.");
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        var actorExists = await SqlRouteAuthorizationLocks.AcquireAsync(db, actorId, [business], cancellationToken);
        if (!await sessions.IsValidAsync(actorId, cancellationToken)) return new("session_invalid");
        var owner = business.OwnerAccountId;
        business = (await SqlRouteAuthorizationLocks.RevalidateOwnersAsync(db, [business], cancellationToken))[0];
        var read = await authorization.EvaluateReadForTransactionAsync(new(actorId, ProtectedBusinessAction.Read,
            studentId, business.State, business.OwnerAccountId, null, "Student"), cancellationToken);
        async Task<StudentGradeRevisionsResult> DeniedAsync(string code)
        {
            audit.Stage(new SecurityEvent(actorExists ? actorId : null, SecurityEventAction.BusinessReadDenied,
                SecurityEventOutcome.Denied, clock.UtcNow.ToUniversalTime())
            { TargetType = "Student", TargetId = studentId.ToString("D"), AuthorizationBasis = AuthorizationBasis.Denied,
                Reason = code == "grade_permission_denied" ? "GradeHistoryDenied" : "StudentHistoryDenied" });
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new(code);
        }
        async Task<StudentGradeRevisionsResult> GradeDeniedAsync()
        {
            if (!await sessions.IsValidAsync(actorId, cancellationToken)) return new("session_invalid");
            var currentRead = await authorization.EvaluateReadForTransactionAsync(new(actorId, ProtectedBusinessAction.Read,
                studentId, business.State, business.OwnerAccountId, null, "Student"), cancellationToken);
            if (!currentRead.Allowed) return await DeniedAsync("permission_denied");
            if (!await sessions.IsValidAsync(actorId, cancellationToken)) return new("session_invalid");
            return await DeniedAsync("grade_permission_denied");
        }
        if (!read.Allowed || owner != business.OwnerAccountId) return await DeniedAsync("permission_denied");
        if (!await historyAuthorization.CanReadAsync(actorId, business, cancellationToken)) return await GradeDeniedAsync();
        var records = await (from revision in db.ActivityResultRevisions.AsNoTracking()
            join result in db.ActivityResults.AsNoTracking() on revision.ResultId equals result.Id
            join assignment in db.ActivityAssignments.AsNoTracking() on result.AssignmentId equals assignment.Id
            join activity in db.CatalogActivities.AsNoTracking() on assignment.ActivityId equals activity.Id
            join type in db.ActivityTypes.AsNoTracking() on assignment.TypeId equals type.Id
            join actor in db.Accounts.AsNoTracking() on revision.ActorId equals actor.Id
            where assignment.StudentId == studentId
            select new { AssignmentId = assignment.Id, ActivityName = activity.Name, TypeName = type.Name,
                assignment.CriterionSnapshot, assignment.TemplateSnapshot, Revision = revision, ActorLabel = actor.Email }).ToArrayAsync(cancellationToken);
        var items = records.Select(row => new StudentGradeRevision(row.AssignmentId, row.ActivityName, row.TypeName,
            GradeHistoryProjection.Create(AssignmentResultConfiguration.Read(row.CriterionSnapshot, row.TemplateSnapshot),
                row.Revision.Id, row.Revision.ActorId, row.Revision.CreatedAtUtc,
                JsonSerializer.Deserialize<ActivityResultValues>(row.Revision.Values, JsonOptions)
                    ?? throw new InvalidOperationException("La revisión no contiene valores válidos."), row.ActorLabel))).ToArray();
        if (!await historyAuthorization.CanReadAsync(actorId, business, cancellationToken)) return await GradeDeniedAsync();
        if (!await sessions.IsValidAsync(actorId, cancellationToken)) return new("session_invalid");
        await transaction.CommitAsync(cancellationToken);
        return new("ok", items);
    }
}
