using System.Globalization;
using Hub.Business.RouteAssignments;

namespace Hub.Business.Reports;

/// <summary>Representa en Excel las mismas columnas y etiquetas de cada tabla.</summary>
public static class ReportExportProjection
{
    private static readonly CultureInfo CostaRica = CultureInfo.GetCultureInfo("es-CR");

    public static IReadOnlyList<ReportCell> ActivityTracking(ReportRow row, IReadOnlyList<string> columns) =>
        columns.Select(id => id switch
        {
            "route" => ReportCell.Available(row.RouteName),
            "activity" => ReportCell.Available(row.ActivityName),
            "activityType" => ReportCell.Available(row.ActivityTypeName),
            "assigned" => ReportCell.Available(row.Assigned),
            "inProgress" => ReportCell.Available(row.InProgress),
            "completed" => ReportCell.Available(row.Completed),
            _ => throw InvalidColumn()
        }).ToArray();

    public static IReadOnlyList<ReportCell> StudentRouteProgress(StudentRouteProgressItem row, IReadOnlyList<string> columns) =>
        columns.Select(id => id switch
        {
            "student" => Value(row.Student),
            "identification" => Value(row.Identification),
            "firstName" => OptionalValue(row.FirstName),
            "lastName" => OptionalValue(row.LastName),
            "email" => OptionalValue(row.Email),
            "phone" => OptionalValue(row.Phone),
            "localStudentId" => OptionalValue(row.LocalStudentId),
            "hubspotDealId" => OptionalValue(row.HubspotDealId),
            "hubspotContactId" => OptionalValue(row.HubspotContactId),
            "associationGeneration" => OptionalValue(row.AssociationGeneration),
            "pipeline" => OptionalValue(row.Pipeline),
            "technicalSpecialty" => OptionalValue(row.TechnicalSpecialty),
            "hubspotSpecialty" => OptionalValue(row.HubspotSpecialty),
            "archived" => OptionalValue(row.Archived),
            "specialty" => Value(row.Specialty),
            "coordination" => Value(row.Coordination),
            "period" => Value(row.Period),
            "businessState" => ReportCell.Available(row.BusinessState),
            "route" => CurrentRoute(row.CurrentRoute),
            "progress" => Progress(row.RouteProgress),
            "trackingStatus" => ReportCell.Available(row.TrackingStatus switch
            {
                "green" => "Adecuado", "yellow" => "Atención", "orange" => "Prioridad alta",
                "red" => "Crítico", "no_results" => "Sin resultados",
                "insufficient_results" => "Sin resultados suficientes", "no_route" => "Sin ruta",
                _ => "No disponible"
            }),
            _ => throw InvalidColumn()
        }).ToArray();

    public static IReadOnlyList<ReportCell> StudentActivityResults(StudentActivityResultsItem row, IReadOnlyList<string> columns) =>
        columns.Select(id => id switch
        {
            "student" => Value(row.Student),
            "identification" => Value(row.Identification),
            "firstName" => OptionalValue(row.FirstName),
            "lastName" => OptionalValue(row.LastName),
            "email" => OptionalValue(row.Email),
            "phone" => OptionalValue(row.Phone),
            "localStudentId" => OptionalValue(row.LocalStudentId),
            "hubspotDealId" => OptionalValue(row.HubspotDealId),
            "hubspotContactId" => OptionalValue(row.HubspotContactId),
            "associationGeneration" => OptionalValue(row.AssociationGeneration),
            "pipeline" => OptionalValue(row.Pipeline),
            "technicalSpecialty" => OptionalValue(row.TechnicalSpecialty),
            "hubspotSpecialty" => OptionalValue(row.HubspotSpecialty),
            "archived" => OptionalValue(row.Archived),
            "period" => Value(row.Period),
            "businessState" => ReportCell.Available(row.BusinessState),
            "coordination" => Value(row.Coordination),
            "activity" => ReportCell.Available(row.Activity.Name + "\n" + row.Activity.Type),
            "criterion" => Meaning(row.Criterion, new Dictionary<string, string>
                { ["approved"] = "Aprobado", ["failed"] = "Reprobado", ["pending"] = "Pendiente", ["in_progress"] = "En progreso" }),
            "route" => row.Route.State == "none" ? ReportCell.Available("Sin ruta") :
                row.Route.State == "available" && row.Route.Value is { } route
                    ? ReportCell.Available(route.Name + " · v" + route.Version) : ReportCell.Unavailable(),
            "result" => Result(row),
            "capture" => Meaning(row.Capture, new Dictionary<string, string> { ["complete"] = "Completa", ["incomplete"] = "Faltan datos" }),
            "activityCompletion" => Meaning(row.ActivityCompletion, new Dictionary<string, string> { ["completed"] = "Sí", ["not_completed"] = "No" }),
            "fields" => Fields(row),
            _ => throw InvalidColumn()
        }).ToArray();

    private static ReportCell OptionalValue(IndividualValue? value) => value is null ? ReportCell.Unavailable() : Value(value);

    private static ReportCell Value(IndividualValue value) => value.State switch
    {
        "available" when value.Value is not null => ReportCell.Available(value.Value),
        "missing" => ReportCell.Missing(),
        _ => ReportCell.Unavailable()
    };

    private static ReportCell Meaning(IndividualValue value, IReadOnlyDictionary<string, string> labels) =>
        value.State == "available" ? value.Value is not null && labels.TryGetValue(value.Value, out var label)
            ? ReportCell.Available(label) : ReportCell.Unavailable() : Value(value);

    private static ReportCell CurrentRoute(CurrentRouteValue route) => route.Status switch
    {
        "no_route" => ReportCell.Available("Sin ruta"),
        "available" when route.Name is not null && route.VersionNumber.HasValue =>
            ReportCell.Available(route.Name + " · v" + route.VersionNumber.Value),
        _ => ReportCell.Unavailable()
    };

    private static ReportCell Progress(RouteProgressValue progress)
    {
        if (progress.Status == "no_route") return ReportCell.Available("0 %");
        if (progress.Status != "available" || progress.Completed is null || progress.Total is null || progress.Percentage is null)
            return ReportCell.Unavailable();
        var approximate = progress.Total.Value > 0 && progress.Completed.Value * 10000m !=
            decimal.Round(progress.Percentage.Value * 100m, 0, MidpointRounding.AwayFromZero) * progress.Total.Value;
        return ReportCell.Available($"{progress.Completed}/{progress.Total} · {(approximate ? "≈" : "")}{progress.Percentage.Value.ToString("0.##", CostaRica)} %");
    }

    private static string Display(IndividualValue value) => value.State switch
    {
        "available" when value.Value is not null => value.Value,
        "missing" => "-",
        _ => "No disponible"
    };

    private static ReportCell Result(StudentActivityResultsItem row)
    {
        var parts = new List<string> { Display(row.Result) };
        if (row.Modules.State == "unavailable") parts.Add("No disponible");
        else parts.AddRange(row.Modules.Items.Select(module => module.Name + ": " + Display(module.Result)));
        return ReportCell.Available(string.Join("\n", parts));
    }

    private static ReportCell Fields(StudentActivityResultsItem row) => row.Fields.State == "unavailable"
        ? ReportCell.Unavailable()
        : ReportCell.Available(string.Join("\n", row.Fields.Items.Select(field =>
            field.Name + (field.Required ? " (requerido)" : "") + ": " + Display(field.Value))));

    private static ArgumentException InvalidColumn() => new("Columna inválida.");
}
