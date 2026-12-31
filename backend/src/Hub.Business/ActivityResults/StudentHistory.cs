using Hub.Business.RouteAssignments;
using Hub.Business.Search;

namespace Hub.Business.ActivityResults;

public sealed record StudentGradeRevision(Guid AssignmentId, string ActivityName, string TypeName, GradeHistoryItem Revision);
public sealed record StudentGradeRevisionsResult(string Code, IReadOnlyList<StudentGradeRevision>? Items = null);
public interface IStudentGradeRevisionsQuery
{
    Task<StudentGradeRevisionsResult> FindAsync(Guid actorId, Guid studentId, CancellationToken cancellationToken);
}

public sealed record StudentHistoryGrade(decimal? Previous, decimal? Current, bool PreviousKnown,
    IReadOnlyList<StudentHistoryGradeModule> Modules);
public sealed record StudentHistoryGradeModule(string Name, decimal? Previous, decimal? Current, bool PreviousKnown);
public sealed record StudentHistoryEvent(string Id, string Kind, string Name, Guid? AssignmentId, string? TypeName,
    DateTimeOffset? Date, string? Actor, string? Reason = null, string? PreviousUnitName = null, StudentHistoryGrade? Grade = null);
public sealed record StudentHistoryPage(IReadOnlyList<StudentHistoryEvent> Items, int Offset, int Limit, bool HasMore, bool GradesRestricted);
public sealed record StudentHistoryResult(string Code, StudentHistoryPage? Page = null);
public sealed record StudentHistoryFilter(string? Kind, string? Activity, DateOnly? From, DateOnly? To, string? Actor, int Offset, int Limit);

/// <summary>Reúne eventos autorizados antes de filtrar y paginar la cronología.</summary>
public sealed class StudentHistoryService(IStudentActivityAssignmentsQuery assignments, IStudentGradeRevisionsQuery grades)
{
    public async Task<StudentHistoryResult> FindAsync(Guid actorId, Guid studentId, StudentHistoryFilter filter, CancellationToken token)
    {
        if (actorId == Guid.Empty || studentId == Guid.Empty || !ActivityResultPaging.IsValid(filter.Offset, filter.Limit) ||
            (filter.From.HasValue && filter.To.HasValue && filter.From > filter.To) ||
            (!string.IsNullOrEmpty(filter.Kind) && filter.Kind is not ("route" or "assigned" or "retired" or "grade"))) return new("invalid_input");
        var source = await assignments.FindAsync(actorId, studentId, token);
        if (source.Code != "ok" || source.Assignments is null || source.RouteAssignments is null) return new(source.Code == "ok" ? "unavailable" : source.Code);
        var gradeSource = await grades.FindAsync(actorId, studentId, token);
        var restricted = gradeSource.Code == "grade_permission_denied";
        if (!restricted && (gradeSource.Code != "ok" || gradeSource.Items is null)) return new(gradeSource.Code == "ok" ? "unavailable" : gradeSource.Code);
        var events = new List<StudentHistoryEvent>();
        events.AddRange(source.RouteAssignments.Select(x => new StudentHistoryEvent($"route-{x.RouteAssignmentId}", "route", x.RouteName, null, null, x.AssignedAtUtc, x.AssignedBy)));
        foreach (var item in source.Assignments)
        {
            events.Add(new($"assigned-{item.AssignmentId}", "assigned", item.ActivityName, item.AssignmentId, item.TypeName, item.AssignedAtUtc, item.AssignedBy));
            if (!item.IsActive) events.Add(new($"retired-{item.AssignmentId}", "retired", item.ActivityName, item.AssignmentId, item.TypeName,
                item.RetiredAtUtc, item.RetiredBy, item.RetirementReason, item.PreviousUnitName));
        }
        if (!restricted) events.AddRange(ProjectGrades(gradeSource.Items!));
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/Costa_Rica");
        var filtered = events.Where(x => (string.IsNullOrEmpty(filter.Kind) || x.Kind == filter.Kind) &&
            (string.IsNullOrWhiteSpace(filter.Activity) || (x.Kind != "route" && TextSearch.Contains(x.Name, filter.Activity))) && TextSearch.Contains(x.Actor, filter.Actor) &&
            (!filter.From.HasValue || (x.Date.HasValue && DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(x.Date.Value, zone).DateTime) >= filter.From)) &&
            (!filter.To.HasValue || (x.Date.HasValue && DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(x.Date.Value, zone).DateTime) <= filter.To)))
            .OrderByDescending(x => x.Date).ThenBy(x => x.Id, StringComparer.Ordinal).Skip(filter.Offset).Take(filter.Limit + 1).ToArray();
        return new("ok", new(filtered.Take(filter.Limit).ToArray(), filter.Offset, filter.Limit, filtered.Length > filter.Limit, restricted));
    }

    /// <summary>Compara instantáneas por asignación; las marcas de tiempo iguales no establecen su orden real.</summary>
    public static IReadOnlyList<StudentHistoryEvent> ProjectGrades(IReadOnlyList<StudentGradeRevision> revisions)
    {
        var events = new List<StudentHistoryEvent>();
        foreach (var group in revisions.GroupBy(x => x.AssignmentId))
        {
            var rows = group.OrderBy(x => x.Revision.CreatedAt).ThenBy(x => x.Revision.RevisionId).ToArray();
            for (var index = 0; index < rows.Length; index++)
            {
                var row = rows[index]; var current = row.Revision; var previous = index > 0 ? rows[index - 1].Revision : null;
                var sameTime = (index > 0 && rows[index - 1].Revision.CreatedAt == current.CreatedAt) ||
                    (index + 1 < rows.Length && rows[index + 1].Revision.CreatedAt == current.CreatedAt);
                var previousAmbiguous = index > 1 && rows[index - 2].Revision.CreatedAt == previous!.CreatedAt;
                var known = previous is not null && !sameTime && !previousAmbiguous;
                var modules = current.Modules.Select(module => new StudentHistoryGradeModule(module.Name,
                    known ? previous!.Modules.FirstOrDefault(x => x.ModuleId == module.ModuleId)?.Grade : null, module.Grade, known)).ToArray();
                if (previous is null && current.Grade is null && current.Modules.All(x => x.Grade is null)) continue;
                if (current.Grade is null && current.Modules.Count == 0 && (previous is null || previous.Grade is null && previous.Modules.Count == 0)) continue;
                if (known && current.Grade == previous!.Grade && current.Modules.Count == previous.Modules.Count &&
                    current.Modules.All(x => previous.Modules.Any(p => p.ModuleId == x.ModuleId && p.Grade == x.Grade))) continue;
                events.Add(new($"grade-{current.RevisionId}", "grade", row.ActivityName, row.AssignmentId, row.TypeName,
                    current.CreatedAt, current.ActorLabel, Grade: new(known ? previous!.Grade : null, current.Grade, known, modules)));
            }
        }
        return events;
    }
}
