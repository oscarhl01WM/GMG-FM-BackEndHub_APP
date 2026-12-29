using System.Text.Json;
using Hub.Business.Activities;
using Hub.Business.ActivityResults;
using Xunit;

namespace Hub.UnitTests.ActivityResults;

public sealed class GradeHistoryServiceTests
{
    private static JsonElement J<T>(T value) => JsonSerializer.SerializeToElement(value);

    [Fact]
    public void HistoryPaginationPreservesOrderAndSignalsTheNextPage()
    {
        var page = ActivityResultPaging.Create(new[] { "primera", "segunda", "siguiente" }, 10, 2);
        Assert.Equal(new[] { "primera", "segunda" }, page.Items);
        Assert.Equal(10, page.Offset);
        Assert.Equal(2, page.Limit);
        Assert.True(page.HasMore);
        Assert.False(ActivityResultPaging.Create(new[] { "última" }, 12, 2).HasMore);
        Assert.Throws<ArgumentOutOfRangeException>(() => ActivityResultPaging.Create(Array.Empty<string>(), -1, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => ActivityResultPaging.Create(Array.Empty<string>(), 0, 101));
    }
    [Fact]
    public void ProjectsOnlyGradesActorAndTimeWithoutLocalOrApprovalValues()
    {
        var module = Guid.NewGuid(); var field = Guid.NewGuid(); var actor = Guid.NewGuid();
        var configuration = new AssignmentResultConfiguration(new("modules", null),
            new(1, [], [new(module, "Módulo", new("minimumGrade", 70))], [new(field, "Privado", "text", false)]));
        var values = new ActivityResultValues(null, [new(module, J(88))], [new(field, J("dato privado"))]);
        var timestamp = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        var item = GradeHistoryProjection.Create(configuration, Guid.NewGuid(), actor, timestamp, values);
        Assert.Equal(actor, item.ActorId);
        Assert.Equal(timestamp, item.CreatedAt);
        Assert.Equal(88, Assert.Single(item.Modules).Grade);
        Assert.DoesNotContain("dato privado", JsonSerializer.Serialize(item));
    }

    [Fact]
    public void IgnoresBooleanApprovalAndDoesNotInventMissingGrades()
    {
        var configuration = new AssignmentResultConfiguration(new("attendance", null), new(1, [], [], []));
        var item = GradeHistoryProjection.Create(configuration, Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow,
            new ActivityResultValues(J(true), [], []));
        Assert.Null(item.Grade);
        Assert.Empty(item.Modules);
    }
}