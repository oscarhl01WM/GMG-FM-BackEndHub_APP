using System.Globalization;
using System.Text.Json;
using Hub.Business.Activities;
using Hub.Business.ActivityResults;
using Hub.Business.ActivityTypes;

namespace Hub.Business.Reports;

/// <summary>Interpreta el resultado y sus campos usando solo la configuración capturada.</summary>
public static class StudentActivityResultsProjection
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static IndividualResult? Project(string criterionSnapshot, string templateSnapshot, bool hasResult, string? storedValues)
    {
        try
        {
            var configuration = AssignmentResultConfiguration.Read(criterionSnapshot, templateSnapshot);
            var values = hasResult
                ? JsonSerializer.Deserialize<ActivityResultValues>(storedValues ?? throw new InvalidOperationException(), Options)
                    ?? throw new InvalidOperationException()
                : ActivityResultValueFactory.Empty(configuration);
            var evaluated = ActivityResultEvaluator.Evaluate(configuration, values, values, allowHistoricalInvalidPhone: true);
            var criterion = evaluated.CriterionState switch
            {
                "passed" => "approved", "failed" => "failed", "pending" => "pending", "in_progress" => "in_progress",
                _ => throw new InvalidOperationException()
            };
            var fields = values.Fields.ToDictionary(item => item.FieldId);
            var special = configuration.Template.SpecialProperties.Select(field => new IndividualField(field.Name,
                field.IsRequiredForCompletion, FormatField(fields[field.Id].Value, field.Options))).ToArray();
            var local = configuration.Template.LocalFields.Select(field => new IndividualField(field.Name,
                field.IsRequiredForCompletion, FormatField(fields[field.Id].Value, null))).ToArray();
            var moduleValues = values.Modules.ToDictionary(item => item.ModuleId);
            var modules = configuration.Criterion.Kind == "modules"
                ? configuration.Template.Modules.Select(module => new IndividualModule(module.Name,
                    FormatCriterion(module.Criterion!, moduleValues[module.Id].Value))).ToArray() : [];
            IndividualValue result;
            if (configuration.Criterion.Kind == "modules")
            {
                var captured = values.Modules.Where(item => ActivityResultValueRules.IsPresent(item.Value))
                    .ToDictionary(item => item.ModuleId, item => item.Value!.Value);
                var passed = configuration.Template.Modules.Count(module => ActivityResultEvaluator.EvaluateCriterion(
                    module.Criterion!, captured.TryGetValue(module.Id, out var value) ? value : null, [], new Dictionary<Guid, JsonElement>()) == "passed");
                result = new("available", $"{passed} de {configuration.Template.Modules.Count} módulos aprobados");
            }
            else result = FormatCriterion(configuration.Criterion, values.CriterionValue);
            return new(new("available", criterion), new("available", evaluated.MissingRequiredFieldIds.Count == 0 ? "complete" : "incomplete"),
                new("available", evaluated.WouldComplete ? "completed" : "not_completed"), result,
                new("available", modules), new("available", special.Concat(local).ToArray()));
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException or
                                      NullReferenceException or KeyNotFoundException or FormatException or OverflowException)
        { return null; }
    }

    private static IndividualValue FormatCriterion(ActivityCriterion criterion, JsonElement? value)
    {
        if (!ActivityResultValueRules.IsPresent(value)) return new("missing");
        var item = value!.Value;
        return criterion.Kind switch
        {
            "minimumGrade" => new("available", item.GetDecimal().ToString("0.##", CultureInfo.InvariantCulture)),
            "attendance" => new("available", item.GetBoolean() ? "Asistió" : "No asistió"),
            "passFail" => new("available", item.GetBoolean() ? "Aprobado" : "Reprobado"),
            _ => throw new InvalidOperationException()
        };
    }

    private static IndividualValue FormatField(JsonElement? value, IReadOnlyList<ActivityOptionView>? options)
    {
        if (!ActivityResultValueRules.IsPresent(value)) return new("missing");
        var item = value!.Value;
        string Label(string text) => options?.FirstOrDefault(option => option.Value == text)?.Label ?? text;
        var display = item.ValueKind switch
        {
            JsonValueKind.String => Label(item.GetString()!),
            JsonValueKind.Number => item.GetRawText(),
            JsonValueKind.True => "Sí",
            JsonValueKind.False => "No",
            JsonValueKind.Array => string.Join(", ", item.EnumerateArray().Select(entry => Label(entry.GetString()!))),
            _ => throw new InvalidOperationException()
        };
        return new("available", display);
    }
}
