using System.Text.Json.Serialization;
using Hub.Business.RouteAssignments;

namespace Hub.Business.ActivityResults;

/// <summary>El destino y las correspondencias nunca se reciben desde el cliente.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ActivitySendProposal([property: JsonRequired] Guid OperationId, [property: JsonRequired] string Mode,
    [property: JsonRequired] string Version, ActivityResultValues? Values, bool CorrectionConfirmed);
public sealed record ActivitySendWrite(Guid ActorId, Guid StudentId, Guid AssignmentId, ActivitySendProposal Proposal);
public sealed record ActivitySendAccepted(Guid OperationId, string State, string ResultVersion);

public interface IActivitySendRequestStore
{
    Task<Guid?> FindStudentIdAsync(Guid assignmentId, CancellationToken token);
    Task<ActivitySendAccepted> StageAsync(ActivitySendWrite request, CancellationToken token);
}

public interface IActivitySendRequestService
{
    Task<RouteMutationAuthorizationResult<ActivitySendAccepted>> AcceptAsync(Guid actorId, Guid assignmentId,
        ActivitySendProposal? proposal, CancellationToken token);
}

/// <summary>Autoriza y acepta una solicitud dentro de la misma transacción de mutación.</summary>
public sealed class SendRequestService(IActivitySendRequestStore store, IAssignmentBusinessContextSource source,
    IRouteAssignmentMutationAuthorizer authorizer, IActivityResultSessionValidator sessions) : IActivitySendRequestService
{
    public async Task<RouteMutationAuthorizationResult<ActivitySendAccepted>> AcceptAsync(Guid actorId, Guid assignmentId,
        ActivitySendProposal? proposal, CancellationToken token)
    {
        if (actorId == Guid.Empty || assignmentId == Guid.Empty || proposal is null || proposal.OperationId == Guid.Empty ||
            !ActivityResultWriteGuards.IsValidVersion(proposal.Version) ||
            (proposal.Mode == "saved" && (proposal.Values is not null || proposal.CorrectionConfirmed || proposal.Version == ActivityResultWriteGuards.AbsentVersion)) ||
            (proposal.Mode == "saveAndSend" && proposal.Values is null) || proposal.Mode is not ("saved" or "saveAndSend"))
            throw new ActivityResultWriteException("invalid_input");
        var studentId = await store.FindStudentIdAsync(assignmentId, token);
        if (studentId is null || studentId == Guid.Empty) throw new ActivityResultWriteException("not_found");
        var business = await source.FindCurrentAsync(actorId, studentId.Value, token);
        if (business is null) throw new ActivityResultWriteException("not_found");
        if (business.StudentId != studentId) throw new InvalidOperationException("El contexto del negocio no coincide con la asignación.");
        return await authorizer.ExecuteAsync(actorId, business, async innerToken =>
        {
            if (!await sessions.IsValidAsync(actorId, innerToken)) throw new ActivityResultWriteException("session_invalid");
            var accepted = await store.StageAsync(new(actorId, studentId.Value, assignmentId, proposal), innerToken);
            if (!await sessions.IsValidAsync(actorId, innerToken)) throw new ActivityResultWriteException("session_invalid");
            return accepted;
        }, token);
    }
}
