namespace Hub.Repositories.Persistence;

/// <summary>Fila vigente de resultado; se actualiza con su versión de concurrencia.</summary>
public sealed class ActivityResultRow
{
    public Guid Id { get; set; }
    public Guid AssignmentId { get; set; }
    public Guid Version { get; set; }
    public string Values { get; set; } = "";
    public string CriterionState { get; set; } = "pending";
    public bool IsComplete { get; set; }
}

/// <summary>Instantánea de resultado que solo se inserta.</summary>
public sealed class ActivityResultRevisionRow
{
    public Guid Id { get; set; }
    public Guid ResultId { get; set; }
    public Guid ActorId { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public string Values { get; set; } = "";
}
/// <summary>Control institucional singleton; sin fila el estado es desconocido.</summary>
public sealed class SyncCapabilityStateRow
{
    public int Id { get; set; }
    public int State { get; set; }
}