using System.Globalization;
using ClosedXML.Excel;
using Hub.Business.Reports;

namespace Hub.Api.Reports;

/// <summary>Genera el libro completo en memoria antes de permitir su descarga.</summary>
public sealed class ReportWorkbookWriter : IReportWorkbookWriter
{
    private const int ExcelRowsPerSheet = 1_048_576;
    private const int DataRowsPerSheet = ExcelRowsPerSheet - 1;
    private const int MaxColumns = 16_384;
    private const int MaxTextLength = 32_767;

    public byte[] Write(IReadOnlyList<ReportColumn> columns, IReadOnlyList<IReadOnlyList<ReportCell>> rows,
        string missingText = "Sin dato")
    {
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(missingText);
        if (columns.Count is 0 or > MaxColumns)
            throw new ArgumentException("La cantidad de columnas no puede representarse en Excel.", nameof(columns));

        using var workbook = new XLWorkbook();
        var sheet = CreateSheet(workbook, columns, 1);
        for (var index = 0; index < rows.Count; index++)
        {
            var row = rows[index] ?? throw new ArgumentException("La fila no puede ser nula.", nameof(rows));
            if (row.Count != columns.Count)
                throw new ArgumentException("La fila no coincide con las columnas seleccionadas.", nameof(rows));
            var (sheetNumber, rowNumber) = PositionForRow(index);
            if (sheetNumber > workbook.Worksheets.Count) sheet = CreateSheet(workbook, columns, sheetNumber);
            for (var column = 0; column < row.Count; column++)
                WriteCell(sheet.Cell(rowNumber, column + 1), row[column], missingText);
        }

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    /// <summary>Calcula la hoja y fila de Excel sin reservar las filas anteriores.</summary>
    public static (int Sheet, int Row) PositionForRow(long rowIndex)
    {
        if (rowIndex < 0 || rowIndex / DataRowsPerSheet >= int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(rowIndex));
        return ((int)(rowIndex / DataRowsPerSheet) + 1, (int)(rowIndex % DataRowsPerSheet) + 2);
    }

    private static IXLWorksheet CreateSheet(XLWorkbook workbook, IReadOnlyList<ReportColumn> columns, int number)
    {
        var sheet = workbook.Worksheets.Add("Consulta " + number.ToString(CultureInfo.InvariantCulture));
        for (var column = 0; column < columns.Count; column++)
        {
            if (columns[column] is null) throw new ArgumentException("La columna no puede ser nula.", nameof(columns));
            WriteText(sheet.Cell(1, column + 1), columns[column].Label);
        }
        sheet.Row(1).Style.Font.Bold = true;
        sheet.Style.Alignment.WrapText = true;
        return sheet;
    }

    private static void WriteCell(IXLCell cell, ReportCell value, string missingText)
    {
        ArgumentNullException.ThrowIfNull(value);
        switch (value.State)
        {
            case "missing":
                WriteText(cell, missingText);
                return;
            case "unavailable":
                WriteText(cell, "No disponible");
                return;
            case "available":
                WriteAvailable(cell, value.Value);
                return;
            default:
                throw new ReportExportValueException("El estado de un dato no puede representarse.");
        }
    }

    private static void WriteAvailable(IXLCell cell, object? value)
    {
        switch (value)
        {
            case string text:
                WriteText(cell, text);
                break;
            case bool boolean:
                cell.Value = boolean;
                break;
            case byte or sbyte or short or ushort or int or uint:
                cell.Value = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                break;
            case long integer:
                WriteInteger(cell, integer.ToString(CultureInfo.InvariantCulture));
                break;
            case ulong integer:
                WriteInteger(cell, integer.ToString(CultureInfo.InvariantCulture));
                break;
            case decimal number:
                var numberText = number.ToString(CultureInfo.InvariantCulture);
                if (SignificantDigits(numberText) > 15) WriteText(cell, numberText);
                else cell.Value = (double)number;
                break;
            case double number when double.IsFinite(number):
                cell.Value = number;
                break;
            case float number when float.IsFinite(number):
                cell.Value = number;
                break;
            case DateOnly date:
                if (date.Year < 1900) WriteText(cell, date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                else WriteDate(cell, date.ToDateTime(TimeOnly.MinValue));
                break;
            case DateTime date:
                if (date.Year < 1900 || date.Kind != DateTimeKind.Unspecified)
                    WriteText(cell, date.ToString("O", CultureInfo.InvariantCulture));
                else WriteDate(cell, date);
                break;
            case DateTimeOffset date:
                WriteText(cell, date.ToString("O", CultureInfo.InvariantCulture));
                break;
            default:
                throw new ReportExportValueException("El dato no puede representarse sin pérdida.");
        }
    }

    private static void WriteInteger(IXLCell cell, string value)
    {
        if (SignificantDigits(value) > 15) WriteText(cell, value);
        else cell.Value = double.Parse(value, CultureInfo.InvariantCulture);
    }

    private static int SignificantDigits(string value)
    {
        var digits = value.Replace("-", "", StringComparison.Ordinal).Replace(".", "", StringComparison.Ordinal)
            .TrimStart('0');
        return digits.Length;
    }

    private static void WriteDate(IXLCell cell, DateTime value)
    {
        cell.Value = value;
        cell.Style.DateFormat.Format = "yyyy-mm-dd";
    }

    private static void WriteText(IXLCell cell, string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length > MaxTextLength)
            throw new ReportExportValueException("Un dato excede el tamaño de una celda de Excel.");
        // Asignar el valor como texto, nunca como fórmula ni enlace.
        cell.Value = value;
    }
}

/// <summary>Señala que Excel no puede representar un dato sin pérdida.</summary>
public sealed class ReportExportValueException(string message) : Exception(message);
