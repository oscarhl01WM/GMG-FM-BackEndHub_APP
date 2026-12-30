namespace Hub.Models.ActivityResults;

/// <summary>Intención aceptada con la identidad y valores de la versión validada.</summary>
public sealed class SendRequest
{
    public SendRequest(Guid operationId, Guid assignmentId, string businessCrmId, Guid actorId,
        DateTimeOffset acceptedAt, Guid resultVersion, string frozenValues)
    {
        if (operationId == Guid.Empty || assignmentId == Guid.Empty || actorId == Guid.Empty || resultVersion == Guid.Empty)
            throw new ArgumentException("Los identificadores de la solicitud son obligatorios.");
        ArgumentException.ThrowIfNullOrWhiteSpace(businessCrmId);
        if (acceptedAt == default) throw new ArgumentException("La fecha de aceptación es obligatoria.", nameof(acceptedAt));
        ActivityResult.ValidateValues(frozenValues);
        OperationId = operationId;
        AssignmentId = assignmentId;
        BusinessCrmId = businessCrmId;
        ActorId = actorId;
        AcceptedAt = acceptedAt;
        ResultVersion = resultVersion;
        FrozenValues = frozenValues;
    }

    public Guid OperationId { get; }
    public Guid AssignmentId { get; }
    public string BusinessCrmId { get; }
    public Guid ActorId { get; }
    public DateTimeOffset AcceptedAt { get; }
    public Guid ResultVersion { get; }
    public string FrozenValues { get; }
    public SendState State { get; private set; } = SendState.Queued;
}
