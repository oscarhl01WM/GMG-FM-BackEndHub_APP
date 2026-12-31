namespace Hub.Business.DirectActivityAssignments;

/// <summary>Una confirmación independiente; no reproduce respuestas ni reintenta el guardado.</summary>
public sealed class DirectActivityAssignmentService(IDirectActivityAssignmentWriter writer)
{
    public Task<DirectConfirmationResult> ConfirmAsync(Guid actorId, Guid studentId, DirectSingleConfirmationInput input, CancellationToken token)
    {
        if (actorId == Guid.Empty) throw new DirectAssignmentException("session_invalid", DirectFailureScope.Session);
        if (studentId == Guid.Empty) throw new DirectAssignmentException("invalid_input");
        DirectAssignmentInput.RequireConfirmation(input);
        return writer.ConfirmAsync(actorId, studentId, input, token);
    }
}
