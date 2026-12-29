namespace Hub.Models.RouteAssignments;

public enum RouteAssignmentStatus { Active, Historical }

/// <summary>Identidad y estado de una asignación de ruta; la persistencia se acuerda por separado.</summary>
public sealed class RouteAssignment
{
    private readonly byte[] version;

    public RouteAssignment(Guid id, Guid studentId, Guid routeVersionId, Guid createdByUserId,
        DateTimeOffset createdAtUtc, byte[]? version = null)
    {
        if (id == Guid.Empty || studentId == Guid.Empty || routeVersionId == Guid.Empty || createdByUserId == Guid.Empty)
            throw new ArgumentException("Los identificadores de la asignación son obligatorios.");
        Id = id;
        StudentId = studentId;
        RouteVersionId = routeVersionId;
        CreatedByUserId = createdByUserId;
        CreatedAtUtc = createdAtUtc.ToUniversalTime();
        this.version = version?.ToArray() ?? [];
    }

    public Guid Id { get; }
    public Guid StudentId { get; }
    public Guid RouteVersionId { get; }
    public RouteAssignmentStatus Status { get; private set; } = RouteAssignmentStatus.Active;
    public Guid CreatedByUserId { get; }
    public DateTimeOffset CreatedAtUtc { get; }
    public byte[] Version => version.ToArray();

    /// <summary>Conserva la identidad de la versión al reemplazar la ruta vigente.</summary>
    public void MarkHistorical() => Status = RouteAssignmentStatus.Historical;
}
