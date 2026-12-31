using System.Globalization;
using System.Text.Json;
using Hub.Business.Activities;
using Hub.Business.ActivityResults;

namespace Hub.Business.ActivityTracking;

public sealed record TrackingResultProjection(TrackingEvaluation Evaluation, IReadOnlyDictionary<Guid, TrackingValue> Fields);

/// <summary>Proyecta los valores de SEG-01 usando exclusivamente los snapshots de su asignación.</summary>
public static class ActivityTrackingResultsProjection
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static TrackingResultProjection? Project(string criterionSnapshot, string templateSnapshot,
        bool hasResult, string? storedValues)
    {
        try
        {
            var configuration = AssignmentResultConfiguration.Read(criterionSnapshot, templateSnapshot);
            var values = hasResult
                ? JsonSerializer.Deserialize<ActivityResultValues>(storedValues ?? throw new InvalidOperationException(), Options)
                    ?? throw new InvalidOperationException()
                : ActivityResultValueFactory.Empty(configuration);
            // Los valores guardados se comparan consigo mismos para conservar opciones históricas ocultas.
            var evaluated = ActivityResultEvaluator.Evaluate(configuration, values, values, allowHistoricalInvalidPhone: true);
            var state = evaluated.CriterionState switch
            {
                "passed" => "approved", "failed" => "failed", "in_progress" => "in_progress", "pending" => "pending",
                _ => throw new InvalidOperationException()
            };
            var storedFields = values.Fields.ToDictionary(field => field.FieldId);
            var fields = new Dictionary<Guid, TrackingValue>();
            foreach (var property in configuration.Template.SpecialProperties)
            {
                var value = storedFields[property.Id].Value;
                if (!ActivityResultValueRules.IsPresent(value))
                    fields.Add(property.Id, new("missing"));
                else if (property.PropertyType == "select")
                    fields.Add(property.Id, new("available", property.Options!.Single(option => option.Value == value!.Value.GetString()).Label));
                else if (property.PropertyType == "multiSelect")
                    fields.Add(property.Id, new("available", string.Join(", ", value!.Value.EnumerateArray()
                        .Select(item => property.Options!.Single(option => option.Value == item.GetString()).Label))));
                else if (property.PropertyType == "number")
                    fields.Add(property.Id, new("available", value!.Value.GetRawText()));
                else
                    fields.Add(property.Id, new("available", value!.Value.GetString()));
            }
            foreach (var field in configuration.Template.LocalFields)
            {
                var value = storedFields[field.Id].Value;
                fields.Add(field.Id, ActivityResultValueRules.IsPresent(value)
                    ? new("available", value!.Value.GetString()) : new("missing"));
            }
            return new(new(new("available", state), FormatResult(configuration, values)), fields);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException or
                                     NullReferenceException or KeyNotFoundException or FormatException or OverflowException)
        {
            // Un documento ilegible no confirma ausencia ni debe ocultar las demás filas.
            return null;
        }
    }

    private static TrackingValue FormatResult(AssignmentResultConfiguration configuration, ActivityResultValues values)
    {
        if (configuration.Criterion.Kind == "modules")
        {
            var captured = values.Modules.Where(item => item.Value is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) })
                .ToDictionary(item => item.ModuleId, item => item.Value!.Value);
            var passed = configuration.Template.Modules.Count(module => ActivityResultEvaluator.EvaluateCriterion(
                module.Criterion!, captured.TryGetValue(module.Id, out var value) ? value : null, [], new Dictionary<Guid, JsonElement>()) == "passed");
            return new("available", $"{passed} de {configuration.Template.Modules.Count} módulos aprobados");
        }
        if (!ActivityResultValueRules.IsPresent(values.CriterionValue)) return new("missing");
        var value = values.CriterionValue!.Value;
        return configuration.Criterion.Kind switch
        {
            "minimumGrade" => new("available", value.GetDecimal().ToString("0.##", CultureInfo.InvariantCulture)),
            "attendance" => new("available", value.GetBoolean() ? "Asistió" : "No asistió"),
            "passFail" => new("available", value.GetBoolean() ? "Aprobado" : "Reprobado"),
            _ => throw new InvalidOperationException()
        };
    }

}
