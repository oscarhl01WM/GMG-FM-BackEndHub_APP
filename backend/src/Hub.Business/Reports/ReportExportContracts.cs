using System.Text.Json.Serialization;

namespace Hub.Business.Reports;

/// <summary>Descriptor estable de una columna permitida de un reporte.</summary>
public sealed record ReportColumn(string Id, string Label, bool Default, string Type, int MinWidth);

/// <summary>Distingue un valor confirmado de un dato ausente o no disponible.</summary>
public sealed record ReportCell
{
    private ReportCell(string state, object? value) { State = state; Value = value; }

    public string State { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public object? Value { get; }

    public static ReportCell Available(object value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new("available", value);
    }

    public static ReportCell Missing() => new("missing", null);
    public static ReportCell Unavailable() => new("unavailable", null);
}

/// <summary>Selección validada sin parámetros de paginación.</summary>
public sealed class ReportExportSelection
{
    private ReportExportSelection(string report, IReadOnlyList<ReportColumn> columns, bool acceptPartial)
    { Report = report; Columns = columns; AcceptPartial = acceptPartial; }

    public string Report { get; }
    public IReadOnlyList<ReportColumn> Columns { get; }
    public bool AcceptPartial { get; }

    public static ReportExportSelection Create(string report, IReadOnlyList<string> columns, bool acceptPartial,
        IReadOnlySet<string> authorizedIds) =>
        new(report, new ReportColumnCatalog().Select(report, columns, authorizedIds), acceptPartial);
}
