using Hub.Business.Reports;
using Xunit;

namespace Hub.UnitTests.Reports;

public sealed class ReportColumnCatalogTests
{
    [Theory]
    [InlineData("student-route-progress", 9)]
    [InlineData("activity-tracking", 6)]
    [InlineData("student-activity-results", 12)]
    public void DefaultsKeepExistingColumns(string report, int count)
    {
        var columns = new ReportColumnCatalog().Get(report);
        Assert.Equal(count, columns.Count(column => column.Default));
        Assert.Equal(columns.Count, columns.Select(column => column.Id).Distinct().Count());
    }

    [Theory]
    [InlineData("student-route-progress")]
    [InlineData("student-activity-results")]
    public void ExistingProfileFieldsAreOptionalAndRequireAuthorization(string report)
    {
        var catalog = new ReportColumnCatalog();
        var ids = new[] { "firstName", "lastName", "email", "phone" };
        Assert.All(ids, id => Assert.False(Assert.Single(catalog.Get(report), column => column.Id == id).Default));
        Assert.DoesNotContain(catalog.Get(report, new HashSet<string>()), column => ids.Contains(column.Id));
        Assert.Equal(ids, catalog.Select(report, ids, ids.ToHashSet()).Select(column => column.Id));
    }

    [Fact]
    public void AggregateReportDoesNotExposeIndividualFields()
    {
        var ids = new ReportColumnCatalog().Get("activity-tracking").Select(column => column.Id);
        Assert.DoesNotContain("student", ids);
        Assert.DoesNotContain("identification", ids);
        Assert.DoesNotContain("result", ids);
    }

    [Fact]
    public void SelectionRejectsEmptyUnknownDuplicateOrUnauthorizedColumns()
    {
        var catalog = new ReportColumnCatalog();
        var allowed = new HashSet<string> { "route", "completed" };
        Assert.Throws<ArgumentException>(() => catalog.Select("activity-tracking", [], allowed));
        Assert.Throws<ArgumentException>(() => catalog.Select("activity-tracking", ["student"], allowed));
        Assert.Throws<ArgumentException>(() => catalog.Select("activity-tracking", ["route", "route"], allowed));
        Assert.Throws<ArgumentException>(() => catalog.Select("activity-tracking", ["route"], new HashSet<string>()));
        Assert.Throws<ArgumentNullException>(() => catalog.Select("activity-tracking", ["route"], null!));
        Assert.Throws<ArgumentException>(() => catalog.Get("unknown"));
    }

    [Fact]
    public void CatalogOnlyShowsColumnsPermittedForTheActor()
    {
        var catalog = new ReportColumnCatalog();
        var columns = catalog.Get("activity-tracking", new HashSet<string> { "route", "assigned" });
        Assert.Equal(new[] { "route", "assigned" }, columns.Select(column => column.Id));
        Assert.Empty(catalog.Get("activity-tracking", new HashSet<string>()));
    }

    [Fact]
    public void SelectionPreservesVisibleOrder()
    {
        var columns = new ReportColumnCatalog().Select("activity-tracking", ["completed", "route"], new HashSet<string> { "completed", "route" });
        Assert.Equal(new[] { "completed", "route" }, columns.Select(column => column.Id));
    }
}
