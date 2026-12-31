using System.IO.Compression;
using System.Text;
using ClosedXML.Excel;
using Hub.Api.Reports;
using Hub.Business.Reports;
using Xunit;

namespace Hub.UnitTests.Reports;

public sealed class ReportWorkbookWriterTests
{
    private static ReportColumn Col(string id, string label) => new(id, label, true, "text", 120);

    [Fact]
    public void WritesEveryRowInOrderWithExactlyTheRequestedColumns()
    {
        var columns = new[] { Col("identification", "Identificación"), Col("student", "Estudiante") };
        var rows = Enumerable.Range(1, 27).Select(i => (IReadOnlyList<ReportCell>)new[]
        {
            ReportCell.Available(i.ToString("D4")), ReportCell.Available("Persona " + i)
        }).ToArray();

        var bytes = new ReportWorkbookWriter().Write(columns, rows);
        using var book = new XLWorkbook(new MemoryStream(bytes));
        var sheet = book.Worksheet(1);
        Assert.Single(book.Worksheets);
        Assert.Equal("Identificación", sheet.Cell(1, 1).GetString());
        Assert.Equal("Estudiante", sheet.Cell(1, 2).GetString());
        Assert.Equal("0001", sheet.Cell(2, 1).GetString());
        Assert.Equal("Persona 27", sheet.Cell(28, 2).GetString());
        Assert.Equal(28, sheet.LastRowUsed()!.RowNumber());
        Assert.Equal(2, sheet.LastColumnUsed()!.ColumnNumber());
    }

    [Theory]
    [InlineData("=1+1")]
    [InlineData("+123")]
    [InlineData("-123")]
    [InlineData("@SUM(A1)")]
    [InlineData("https://example.invalid")]
    public void WritesExternalTextLiterallyWithoutFormulaOrHyperlink(string text)
    {
        var bytes = new ReportWorkbookWriter().Write([Col("value", "Valor")],
            [new[] { ReportCell.Available(text) }]);
        using var book = new XLWorkbook(new MemoryStream(bytes));
        var cell = book.Worksheet(1).Cell(2, 1);
        Assert.Equal(XLDataType.Text, cell.DataType);
        Assert.Equal(text, cell.GetString());
        Assert.True(string.IsNullOrEmpty(cell.FormulaA1));
        using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        foreach (var entry in archive.Entries.Where(item => item.FullName.EndsWith(".rels", StringComparison.Ordinal)))
        {
            using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
            Assert.DoesNotContain("/hyperlink", reader.ReadToEnd(), StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void PreservesMissingUnavailableZeroFalseDatesAndLargeIdentifiers()
    {
        var columns = Enumerable.Range(0, 6).Select(i => Col("c" + i, "C" + i)).ToArray();
        var rows = new[] { (IReadOnlyList<ReportCell>)new[]
        {
            ReportCell.Missing(), ReportCell.Unavailable(), ReportCell.Available(0),
            ReportCell.Available(false), ReportCell.Available(new DateOnly(2024, 3, 1)),
            ReportCell.Available(1234567890123456L)
        } };
        using var book = new XLWorkbook(new MemoryStream(new ReportWorkbookWriter().Write(columns, rows, "-")));
        var sheet = book.Worksheet(1);
        Assert.Equal("-", sheet.Cell(2, 1).GetString());
        Assert.Equal("No disponible", sheet.Cell(2, 2).GetString());
        Assert.Equal(0d, sheet.Cell(2, 3).GetDouble());
        Assert.False(sheet.Cell(2, 4).GetBoolean());
        Assert.Equal(new DateTime(2024, 3, 1), sheet.Cell(2, 5).GetDateTime());
        Assert.Equal(XLDataType.Text, sheet.Cell(2, 6).DataType);
        Assert.Equal("1234567890123456", sheet.Cell(2, 6).GetString());
    }

    [Fact]
    public void PreservesCompositeTextAndLongIntegersEndingInZero()
    {
        const string composite = "Módulo A: 85\nMódulo B: No disponible";
        var bytes = new ReportWorkbookWriter().Write([Col("result", "Resultado"), Col("identification", "Identificación")],
            [new[] { ReportCell.Available(composite), ReportCell.Available(1000000000000000L) }]);
        using var book = new XLWorkbook(new MemoryStream(bytes));
        var sheet = book.Worksheet(1);
        Assert.Equal(composite, sheet.Cell(2, 1).GetString());
        Assert.Equal(XLDataType.Text, sheet.Cell(2, 2).DataType);
        Assert.Equal("1000000000000000", sheet.Cell(2, 2).GetString());
    }

    [Fact]
    public void PlansSheetBoundariesWithoutAllocatingMillionRows()
    {
        Assert.Equal((1, 2), ReportWorkbookWriter.PositionForRow(0));
        Assert.Equal((1, 1048576), ReportWorkbookWriter.PositionForRow(1048574));
        Assert.Equal((2, 2), ReportWorkbookWriter.PositionForRow(1048575));
        Assert.Throws<ArgumentOutOfRangeException>(() => ReportWorkbookWriter.PositionForRow(-1));
    }

    [Fact]
    public void RejectsValuesThatCannotFitWithoutReturningTruncatedWorkbook()
    {
        var writer = new ReportWorkbookWriter();
        Assert.Throws<ReportExportValueException>(() => writer.Write([Col("value", "Valor")],
            [new[] { ReportCell.Available(new string('x', 32768)) }]));
        Assert.Throws<ArgumentException>(() => writer.Write([Col("value", "Valor")],
            [Array.Empty<ReportCell>()]));
    }
}
