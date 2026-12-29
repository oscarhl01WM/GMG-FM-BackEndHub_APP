namespace Hub.Repositories.Persistence;

// Filas de persistencia independientes de los objetos de dominio inmutables.
public sealed class RouteAssignmentRow
{
    public Guid Id { get; set; }
    public Guid StudentId { get; set; }
    public Guid RouteVersionId { get; set; }
    public int Status { get; set; }
    public Guid CreatedByUserId { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public byte[] Version { get; set; } = [];
}

public sealed class ActivityAssignmentRow
{
    public Guid Id { get; set; }
    public Guid StudentId { get; set; }
    public Guid ActivityId { get; set; }
    public Guid TypeId { get; set; }
    public int Status { get; set; }
    public Guid AssignedByUserId { get; set; }
    public DateTimeOffset AssignedAtUtc { get; set; }
    public string CriterionSnapshot { get; set; } = "";
    public string TemplateSnapshot { get; set; } = "";
}

public sealed class RouteUnitLinkRow
{
    public Guid Id { get; set; }
    public Guid RouteAssignmentId { get; set; }
    public Guid StudentId { get; set; }
    public Guid RouteVersionId { get; set; }
    public Guid ActivityAssignmentId { get; set; }
    public Guid ActivityId { get; set; }
    public Guid TypeId { get; set; }
    public Guid? ConcreteUnitId { get; set; }
    public Guid? RequirementUnitId { get; set; }
}

public sealed class RouteActivityExclusionRow
{
    public Guid RouteAssignmentId { get; set; }
    public Guid ActivityId { get; set; }
    public Guid ActorId { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
}

// Evidencia durable del retiro y de la respuesta idempotente; el motivo no se duplica en logs.
public sealed class ActivityRetirementRecordRow
{
    public Guid Id { get; set; }
    public Guid ActorId { get; set; }
    public Guid StudentId { get; set; }
    public Guid AssignmentId { get; set; }
    public Guid ActivityId { get; set; }
    public Guid SecurityEventId { get; set; }
    public byte[] KeyHash { get; set; } = [];
    public string IdempotencyKey { get; set; } = "";
    public string? Reason { get; set; }
    public Guid? RouteAssignmentId { get; set; }
    public Guid? RouteVersionId { get; set; }
    public Guid? ConcreteUnitId { get; set; }
    public Guid? RequirementUnitId { get; set; }
}
