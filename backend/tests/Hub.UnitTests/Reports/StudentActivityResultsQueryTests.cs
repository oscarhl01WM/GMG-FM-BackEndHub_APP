using Hub.Business.ActivityTracking;
using Hub.Repositories.Reports;
using Xunit;

namespace Hub.UnitTests.Reports;

public sealed class StudentActivityResultsQueryTests
{
    [Fact]
    public async Task RetiredRowsAreExcludedWithoutMergingBusinesses()
    {
        var first = Guid.NewGuid(); var second = Guid.NewGuid();
        var rows = new[] { Row(first, false), Row(second, false), Row(first, true) };
        var query = new StudentActivityResultsReportQuery(new Source(rows));
        var result = await query.ReadAsync([first, second], default);
        Assert.Equal(2, result.Count);
        Assert.Contains(result, item => item.StudentId == first);
        Assert.Contains(result, item => item.StudentId == second);
        Assert.DoesNotContain(result, item => item.Retired);
    }
    [Fact]
    public async Task RefusesUnexpectedBusinessFromUnderlyingQuery()
    {
        var query = new StudentActivityResultsReportQuery(new Source([Row(Guid.NewGuid(), false)]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => query.ReadAsync([Guid.NewGuid()], default));
    }
    private static TrackingAssignment Row(Guid business, bool retired) =>
        new(Guid.NewGuid(), business, retired, "Curso", "Actividad", "[]", "{}", null, null, null);
    private sealed class Source(IReadOnlyList<TrackingAssignment> rows) : IActivityTrackingQuery
    {
        public Task<IReadOnlyList<TrackingAssignment>> ReadAsync(IReadOnlyList<Guid> ids, CancellationToken token) => Task.FromResult(rows);
    }
}
