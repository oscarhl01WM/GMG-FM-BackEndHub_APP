using System.Text.Json;
using Hub.Business.ActivityResults;

namespace Hub.Business.Reports;

/// <summary>Evalúa el resultado capturado sin exponer valores individuales.</summary>
public static class ActivityTrackingReportEvaluation
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    /// <returns>Completitud, o null cuando los datos no se pueden evaluar.</returns>
    public static bool? Evaluate(string criterionSnapshot, string templateSnapshot, string? storedValues)
    {
        try
        {
            var configuration = AssignmentResultConfiguration.Read(criterionSnapshot, templateSnapshot);
            var values = storedValues is null
                ? ActivityResultValueFactory.Empty(configuration)
                : JsonSerializer.Deserialize<ActivityResultValues>(storedValues, Options) ?? throw new InvalidOperationException();
            return ActivityResultEvaluator.Evaluate(configuration, values, values, allowHistoricalInvalidPhone: true).WouldComplete;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException or
                                      NullReferenceException or KeyNotFoundException or FormatException or OverflowException)
        {
            return null;
        }
    }
}
