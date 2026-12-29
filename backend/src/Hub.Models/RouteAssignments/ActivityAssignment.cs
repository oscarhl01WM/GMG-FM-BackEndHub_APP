namespace Hub.Models.RouteAssignments;

public enum ActivityAssignmentStatus { Active, Retired }

/// <summary>Asignación de actividad con la configuración capturada al crearla.</summary>
public sealed class ActivityAssignment
{
    public ActivityAssignment(Guid id, Guid studentId, Guid activityId, Guid assignedByUserId,
        DateTimeOffset assignedAtUtc, string criterionSnapshot, string templateSnapshot)
    {
        if (id == Guid.Empty || studentId == Guid.Empty || activityId == Guid.Empty || assignedByUserId == Guid.Empty)
            throw new ArgumentException("Los identificadores de la asignación son obligatorios.");
        ArgumentException.ThrowIfNullOrWhiteSpace(criterionSnapshot);
        ArgumentException.ThrowIfNullOrWhiteSpace(templateSnapshot);
        Id = id;
        StudentId = studentId;
        ActivityId = activityId;
        AssignedByUserId = assignedByUserId;
        AssignedAtUtc = assignedAtUtc.ToUniversalTime();
        CriterionSnapshot = criterionSnapshot;
        TemplateSnapshot = templateSnapshot;
    }

    public Guid Id { get; }
    public Guid StudentId { get; }
    public Guid ActivityId { get; }
    public ActivityAssignmentStatus Status { get; private set; } = ActivityAssignmentStatus.Active;
    public DateTimeOffset AssignedAtUtc { get; }
    public Guid AssignedByUserId { get; }
    public string CriterionSnapshot { get; }
    public string TemplateSnapshot { get; }

    /// <summary>Retira la asignación sin modificar su configuración capturada.</summary>
    public void Retire() => Status = ActivityAssignmentStatus.Retired;
}
