using Hub.Business.ActivityResults;
using Hub.Business.RouteAssignments;
using Xunit;

namespace Hub.UnitTests.ActivityResults;

public sealed class StudentHistoryServiceTests
{
    private static readonly DateTimeOffset Day = new(2026, 1, 2, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Student = Guid.NewGuid();
    private static readonly Guid Actor = Guid.NewGuid();
    private static readonly Guid Assignment = Guid.NewGuid();
    private static readonly Guid Module = Guid.NewGuid();
    private static StudentGradeRevision Revision(DateTimeOffset date, decimal? grade, decimal? module = null) =>
        new(Assignment, "Inglés", "Curso", new(Guid.NewGuid(), Actor, "autor@example.test", date, grade,
            module.HasValue ? [new(Module, "Módulo", module)] : []));

    [Fact]
    public void ComparesRevisionsWithinEachAssignmentAndPreservesZero()
    {
        var first = Revision(Day, 0); var second = Revision(Day.AddDays(1), 85);
        var same = Revision(Day.AddDays(2), 85);
        var other = Revision(Day.AddDays(3), 10) with { AssignmentId = Guid.NewGuid() };
        var events = StudentHistoryService.ProjectGrades([second, other, same, first]);
        Assert.Equal(3, events.Count);
        var correction = Assert.Single(events, x => x.Id == $"grade-{second.Revision.RevisionId}");
        Assert.True(correction.Grade!.PreviousKnown);
        Assert.Equal(0, correction.Grade.Previous);
        Assert.Equal(85, correction.Grade.Current);
        Assert.False(Assert.Single(events, x => x.AssignmentId == other.AssignmentId).Grade!.PreviousKnown);
    }

    [Fact]
    public void DoesNotClaimPreviousValueWhenTimestampsCannotEstablishOrder()
    {
        var first = Revision(Day, null, 70); var second = Revision(Day, null, 80);
        var third = Revision(Day.AddDays(1), null, 90);
        var events = StudentHistoryService.ProjectGrades([first, second, third]);
        Assert.Equal(3, events.Count);
        Assert.All(events, item => Assert.False(Assert.Single(item.Grade!.Modules).PreviousKnown));
    }

    [Fact]
    public async Task FiltersBeforePagingAndUsesCostaRicaDates()
    {
        var grade = Revision(new DateTimeOffset(2026, 1, 3, 2, 0, 0, TimeSpan.Zero), 88);
        var service = new StudentHistoryService(new Assignments(), new Grades("ok", [grade]));
        var filter = new StudentHistoryFilter("grade", "ingles", new(2026, 1, 2), new(2026, 1, 2), "AUTOR", 0, 1);
        var response = await service.FindAsync(Actor, Student, filter, default);
        Assert.Equal("ok", response.Code);
        var item = Assert.Single(response.Page!.Items);
        Assert.Equal("grade", item.Kind);
        Assert.Equal(88, item.Grade!.Current);
        Assert.False(response.Page.HasMore);
    }

    [Fact]
    public async Task PreservesAssignmentHistoryWhenGradeAccessIsDenied()
    {
        var service = new StudentHistoryService(new Assignments(), new Grades("grade_permission_denied", null));
        var response = await service.FindAsync(Actor, Student, new(null, null, null, null, null, 0, 1), default);
        Assert.Equal("ok", response.Code);
        Assert.True(response.Page!.GradesRestricted);
        Assert.True(response.Page.HasMore);
        Assert.Single(response.Page.Items);
        Assert.DoesNotContain(response.Page.Items, x => x.Kind == "grade");
    }

    [Theory]
    [InlineData("permission_denied")]
    [InlineData("session_invalid")]
    [InlineData("authorization_unavailable")]
    public async Task DoesNotReturnPreviouslyReadEventsWhenAccessIsLost(string denial)
    {
        var service = new StudentHistoryService(new Assignments(), new Grades(denial, null));
        var response = await service.FindAsync(Actor, Student, new(null, null, null, null, null, 0, 20), default);
        Assert.Equal(denial, response.Code);
        Assert.Null(response.Page);
    }

    [Fact]
    public async Task RejectsInvalidFiltersAndDoesNotTreatUnavailableGradesAsEmpty()
    {
        var service = new StudentHistoryService(new Assignments(), new Grades("unavailable", null));
        Assert.Equal("invalid_input", (await service.FindAsync(Actor, Student, new("unexpected", null, null, null, null, 0, 20), default)).Code);
        Assert.Equal("invalid_input", (await service.FindAsync(Actor, Student, new(null, null, new(2026, 2, 1), new(2026, 1, 1), null, 0, 20), default)).Code);
        Assert.Equal("unavailable", (await service.FindAsync(Actor, Student, new(null, null, null, null, null, 0, 20), default)).Code);
    }

    private sealed class Assignments : IStudentActivityAssignmentsQuery
    {
        public Task<StudentActivityAssignmentsResult> FindAsync(Guid actorId, Guid studentId, CancellationToken cancellationToken) =>
            Task.FromResult(new StudentActivityAssignmentsResult("ok",
                [new(Assignment, "Inglés", false, false, null, Day.AddDays(2), "Motivo", null, null, null, null, null, Day, "autor", "autor", "Curso")],
                [new(Guid.NewGuid(), "Ruta", Day.AddDays(-1), "autor")]));
    }
    private sealed class Grades(string code, IReadOnlyList<StudentGradeRevision>? items) : IStudentGradeRevisionsQuery
    {
        public Task<StudentGradeRevisionsResult> FindAsync(Guid actorId, Guid studentId, CancellationToken cancellationToken) => Task.FromResult(new StudentGradeRevisionsResult(code, items));
    }
}
