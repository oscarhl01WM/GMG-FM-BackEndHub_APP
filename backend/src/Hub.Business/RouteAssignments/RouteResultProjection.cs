using System.Text.Json;
using Hub.Business.ActivityResults;

namespace Hub.Business.RouteAssignments;

/// <summary>Evalúa un resultado usando la configuración histórica de su asignación.</summary>
public static class RouteResultProjection
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    /// <summary>Devuelve null cuando los datos no permiten confirmar la evaluación o su ausencia.</summary>
    public static RouteUnitResult? Project(string criterionSnapshot, string templateSnapshot, bool hasResult, string? storedValues)
    {
        try
        {
            var configuration = AssignmentResultConfiguration.Read(criterionSnapshot, templateSnapshot);
            var values = hasResult
                ? JsonSerializer.Deserialize<ActivityResultValues>(storedValues ?? throw new InvalidOperationException(), Options)
                    ?? throw new InvalidOperationException()
                : ActivityResultValueFactory.Empty(configuration);
            var evaluated = ActivityResultEvaluator.Evaluate(configuration, values, values, allowHistoricalInvalidPhone: true);
            var captured = ActivityResultValueRules.IsPresent(values.CriterionValue) ||
                values.Modules.Any(value => ActivityResultValueRules.IsPresent(value.Value)) ||
                values.Fields.Any(value => ActivityResultValueRules.IsPresent(value.Value));
            return new(evaluated.CriterionState, captured);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException or
            NullReferenceException or KeyNotFoundException or FormatException or OverflowException)
        {
            return null;
        }
    }
}
