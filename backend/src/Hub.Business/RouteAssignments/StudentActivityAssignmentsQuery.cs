namespace Hub.Business.RouteAssignments;

public sealed record StudentActivityAssignmentView(Guid AssignmentId, string ActivityName, bool IsActive,
    bool CanRetire, string? UnitName, DateTimeOffset? RetiredAtUtc, string? RetirementReason,
    Guid? PreviousRouteAssignmentId, Guid? PreviousRouteVersionId, Guid? PreviousUnitId,
    string? PreviousUnitKind, string? PreviousUnitName, DateTimeOffset AssignedAtUtc,
    string? AssignedBy, string? RetiredBy, string TypeName, Guid ActivityId = default, string? Relation = null);

public sealed record StudentRouteAssignmentHistoryView(Guid RouteAssignmentId, string RouteName, DateTimeOffset AssignedAtUtc, string? AssignedBy);
public sealed record StudentRouteRevisionView(Guid RouteAssignmentId, string Version);

public sealed record StudentActivityAssignmentsResult(string Code,
    IReadOnlyList<StudentActivityAssignmentView>? Assignments = null,
    IReadOnlyList<StudentRouteAssignmentHistoryView>? RouteAssignments = null,
    StudentRouteRevisionView? CurrentRoute = null, bool CanAssignActivities = false);

public interface IStudentActivityAssignmentsQuery
{
    Task<StudentActivityAssignmentsResult> FindAsync(Guid actorId, Guid studentId, CancellationToken cancellationToken);
}
