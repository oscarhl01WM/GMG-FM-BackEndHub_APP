namespace Hub.Repositories.Persistence;

/// <summary>Solicitud durable con el destino y los campos congelados al aceptar.</summary>
public sealed class ActivitySendRequestRow
{
    public Guid OperationId { get; set; }
    public Guid AssignmentId { get; set; }
    public Guid StudentId { get; set; }
    public Guid ActorId { get; set; }
    public string BusinessCrmId { get; set; } = "";
    public Guid ResultVersion { get; set; }
    public string FrozenFields { get; set; } = "";
    public byte[] RequestFingerprint { get; set; } = [];
    public string State { get; set; } = "queued";
    public string? FailureCode { get; set; }
    public DateTimeOffset AcceptedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
    public byte[] Version { get; set; } = [];
}

/// <summary>Solo una operación activa o incierta puede retener una asignación.</summary>
public sealed class ActivitySendAssignmentBarrierRow
{
    public Guid AssignmentId { get; set; }
    public Guid OperationId { get; set; }
}

/// <summary>Exclusión para un destino y propiedad canónicos; la clave se deriva en el servidor.</summary>
public sealed class ActivitySendResourceBarrierRow
{
    public byte[] ResourceKey { get; set; } = [];
    public Guid OperationId { get; set; }
}

/// <summary>Evidencia inmutable: escritura confirmada o comprobación sin escritura.</summary>
public sealed class ActivitySendEvidenceRow
{
    public Guid OperationId { get; set; }
    public Guid AssignmentId { get; set; }
    public Guid ResultVersion { get; set; }
    public string Kind { get; set; } = "";
    public string FieldIdsJson { get; set; } = "";
    public DateTimeOffset RecordedAtUtc { get; set; }
}
