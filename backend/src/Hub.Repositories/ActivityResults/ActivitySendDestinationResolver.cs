using Hub.Models.Students;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hub.Repositories.ActivityResults;

public sealed record ActivitySendDestination(Guid StudentId, Guid AssignmentId, string BusinessCrmId);

/// <summary>Resuelve el ID CRM desde la identidad local bajo la transacción autorizada.</summary>
public sealed class ActivitySendDestinationResolver(HubDbContext db)
{
    public async Task<ActivitySendDestination?> FindLockedAsync(Guid studentId, Guid assignmentId, CancellationToken token)
    {
        if (studentId == Guid.Empty || assignmentId == Guid.Empty) return null;
        if (!db.Database.IsSqlServer() || db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("La resolución del destino requiere una transacción SQL autorizada.");
        var student = await db.Students.FromSqlInterpolated(
            $"SELECT * FROM [STUDENT] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {studentId}")
            .AsNoTracking().SingleOrDefaultAsync(token);
        var assignment = await db.ActivityAssignments.FromSqlInterpolated(
            $"SELECT * FROM [ACTIVITY_ASSIGNMENT] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {assignmentId}")
            .AsNoTracking().SingleOrDefaultAsync(token);
        return Validate(student, assignment);
    }

    public static ActivitySendDestination? Validate(StudentRecord? student, ActivityAssignmentRow? assignment) =>
        student is null || assignment is null || student.Id == Guid.Empty || assignment.Id == Guid.Empty ||
        student.Id != assignment.StudentId || assignment.Status != 0 || string.IsNullOrWhiteSpace(student.HubspotDealId)
            ? null : new(student.Id, assignment.Id, student.HubspotDealId);
}
