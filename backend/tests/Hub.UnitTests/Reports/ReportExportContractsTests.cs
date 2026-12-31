using Hub.Business.Reports;
using Xunit;

namespace Hub.UnitTests.Reports;

public sealed class ReportExportContractsTests
{
    [Fact]
    public void ExportSelectionValidatesReportAndColumnAuthorization()
    {
        var allowed = new HashSet<string> { "route", "completed" };
        Assert.Throws<ArgumentNullException>(() => ReportExportSelection.Create("activity-tracking", ["route"], false, null!));
        Assert.Throws<ArgumentException>(() => ReportExportSelection.Create("activity-tracking", [], false, allowed));
        Assert.Throws<ArgumentException>(() => ReportExportSelection.Create("activity-tracking", ["route", "route"], false, allowed));
        Assert.Throws<ArgumentException>(() => ReportExportSelection.Create("activity-tracking", ["student"], false, allowed));
        Assert.Throws<ArgumentException>(() => ReportExportSelection.Create("unknown", ["route"], false, allowed));
        Assert.Throws<ArgumentException>(() => ReportExportSelection.Create("activity-tracking", ["route"], false, new HashSet<string>()));
        var result = ReportExportSelection.Create("activity-tracking", ["completed", "route"], true, allowed);
        Assert.Equal(new[] { "completed", "route" }, result.Columns.Select(column => column.Id));
        Assert.True(result.AcceptPartial);
    }

    [Fact]
    public void MissingAndUnavailableDoNotCarryValues()
    {
        Assert.Null(ReportCell.Missing().Value);
        Assert.Null(ReportCell.Unavailable().Value);
        Assert.Equal("missing", ReportCell.Missing().State);
        Assert.Equal("unavailable", ReportCell.Unavailable().State);
    }

    [Fact]
    public void FalseAndZeroRemainAvailableValues()
    {
        var zero = ReportCell.Available(0);
        var negative = ReportCell.Available(false);
        Assert.Equal("available", zero.State);
        Assert.Equal(0, zero.Value);
        Assert.Equal("available", negative.State);
        Assert.Equal(false, negative.Value);
        Assert.Throws<ArgumentNullException>(() => ReportCell.Available(null!));
    }
}
