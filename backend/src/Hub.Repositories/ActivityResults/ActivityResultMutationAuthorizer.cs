using Hub.Business.ActivityResults;
using Hub.Business.RouteAssignments;

namespace Hub.Repositories.ActivityResults;

/// <summary>Resuelve el negocio desde la asignación y reutiliza la autorización transaccional de RUT-03.</summary>
public sealed class ActivityResultMutationAuthorizer(IActivityResultRepository results,
    IAssignmentBusinessContextSource businessSource, IRouteAssignmentMutationAuthorizer authorizer, IActivityResultSessionValidator sessions) : IActivityResultMutationAuthorizer, IBulkActivityResultMutationAuthorizer
{
    public async Task<RouteMutationAuthorizationResult<ActivityResultSaved>> SaveAsync(Guid actorId, Guid assignmentId,
        string version, ActivityResultValues values, bool correctionConfirmed, CancellationToken cancellationToken) =>
        await SaveCoreAsync(actorId, assignmentId, version, values, correctionConfirmed, false, cancellationToken);

    Task<RouteMutationAuthorizationResult<ActivityResultSaved>> IBulkActivityResultMutationAuthorizer.SaveAsync(Guid actorId, Guid assignmentId,
        string version, ActivityResultValues values, bool correctionConfirmed, CancellationToken cancellationToken) =>
        SaveCoreAsync(actorId, assignmentId, version, values, correctionConfirmed, true, cancellationToken);

    private async Task<RouteMutationAuthorizationResult<ActivityResultSaved>> SaveCoreAsync(Guid actorId, Guid assignmentId,
        string version, ActivityResultValues values, bool correctionConfirmed, bool skipIfUnchanged, CancellationToken cancellationToken)
    {
        if (actorId == Guid.Empty || assignmentId == Guid.Empty) throw new ActivityResultWriteException("not_found");
        var studentId = await results.FindStudentIdAsync(assignmentId, cancellationToken);
        if (studentId is null || studentId == Guid.Empty) throw new ActivityResultWriteException("not_found");
        var business = await businessSource.FindCurrentAsync(actorId, studentId.Value, cancellationToken);
        if (business is null) throw new ActivityResultWriteException("not_found");
        if (business.StudentId != studentId) throw new InvalidOperationException("El contexto del negocio no coincide con la asignación.");
        return await authorizer.ExecuteAsync(actorId, business, async token =>
        {
            if (!await sessions.IsValidAsync(actorId, token)) throw new ActivityResultWriteException("session_invalid");
            var saved = await results.StageAsync(new ActivityResultWrite(studentId.Value, assignmentId, actorId, version, values, correctionConfirmed, skipIfUnchanged), token);
            if (!await sessions.IsValidAsync(actorId, token)) throw new ActivityResultWriteException("session_invalid");
            return saved;
        }, cancellationToken);
    }
}
