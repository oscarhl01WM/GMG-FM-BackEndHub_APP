using System.Text.Json;
using Hub.Business.Activities;

namespace Hub.Business.ActivityResults;

/// <summary>Evalúa el criterio capturado sin derivar reglas del catálogo vigente.</summary>
public static class ActivityResultEvaluator
{
    /// <summary>Determina el resultado del criterio, independientemente de campos requeridos.</summary>
    public static string EvaluateCriterion(ActivityCriterion criterion, JsonElement? value,
        IReadOnlyList<ActivityModule> modules, IReadOnlyDictionary<Guid, JsonElement> moduleValues)
    {
        ArgumentNullException.ThrowIfNull(criterion);
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(moduleValues);
        if (!ActivityCriteriaRules.IsValidForActivity(criterion)) throw new ArgumentException("Criterio inválido.", nameof(criterion));
        if (criterion.Kind == "modules")
        {
            if (modules.Count == 0) throw new ArgumentException("La actividad requiere módulos.", nameof(modules));
            var ids = new HashSet<Guid>();
            var states = new List<string>();
            foreach (var module in modules)
            {
                if (module is null || module.Id == Guid.Empty || !ids.Add(module.Id) || !ActivityCriteriaRules.IsValidForModule(module.Criterion))
                    throw new ArgumentException("Módulo inválido.", nameof(modules));
                JsonElement? moduleValue = moduleValues.TryGetValue(module.Id, out var found) ? found : null;
                states.Add(EvaluateCriterion(module.Criterion!, moduleValue, [], new Dictionary<Guid, JsonElement>()));
            }
            if (moduleValues.Keys.Any(id => !ids.Contains(id))) throw new ArgumentException("Módulo desconocido.", nameof(moduleValues));
            if (states.Contains("failed")) return "failed";
            if (states.All(state => state == "passed")) return "passed";
            return states.Any(state => state != "pending") ? "in_progress" : "pending";
        }
        if (value is null || value.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return "pending";
        if (criterion.Kind == "minimumGrade")
        {
            if (!ActivityResultValueRules.IsValidGrade(value.Value)) throw new ArgumentException("La calificación no es válida.", nameof(value));
            return value.Value.GetDecimal() >= criterion.Minimum!.Value ? "passed" : "failed";
        }
        if (value.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new ArgumentException("El resultado debe ser explícito.", nameof(value));
        return value.Value.GetBoolean() ? "passed" : "failed";
    }

    /// <summary>Valida un documento completo contra la configuración capturada y calcula su completitud.</summary>
    public static ActivityResultEvaluation Evaluate(AssignmentResultConfiguration configuration,
        ActivityResultValues values, ActivityResultValues? previous, bool allowHistoricalInvalidPhone = false)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(values);
        if (values.Modules is null || values.Fields is null) throw new ArgumentException("Faltan valores del resultado.", nameof(values));
        var template = configuration.Template;
        var moduleIds = template.Modules.Select(module => module.Id).ToHashSet();
        if (values.Modules.Any(item => item is null || !moduleIds.Contains(item.ModuleId)) ||
            values.Modules.Select(item => item.ModuleId).Distinct().Count() != moduleIds.Count || values.Modules.Count != moduleIds.Count)
            throw new ArgumentException("Los módulos no coinciden con la asignación.", nameof(values));
        var properties = template.SpecialProperties.ToDictionary(field => field.Id);
        var localFields = template.LocalFields.ToDictionary(field => field.Id);
        var fieldIds = properties.Keys.Concat(localFields.Keys).ToHashSet();
        if (values.Fields.Any(item => item is null || !fieldIds.Contains(item.FieldId)) ||
            values.Fields.Select(item => item.FieldId).Distinct().Count() != fieldIds.Count || values.Fields.Count != fieldIds.Count)
            throw new ArgumentException("Los campos no coinciden con la asignación.", nameof(values));
        if (configuration.Criterion.Kind == "modules" && values.CriterionValue is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) })
            throw new ArgumentException("El criterio modular no admite un valor directo.", nameof(values));
        if (configuration.Criterion.Kind != "modules" && values.Modules.Any(item => item.Value is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) }))
            throw new ArgumentException("El criterio no admite valores de módulo.", nameof(values));
        var oldFields = previous?.Fields?.ToDictionary(field => field.FieldId) ?? [];
        var missing = new List<Guid>();
        var invalidHistoricalPhone = false;
        foreach (var field in values.Fields)
        {
            oldFields.TryGetValue(field.FieldId, out var old);
            if (properties.TryGetValue(field.FieldId, out var property))
            {
                var invalidField = false;
                if (!ActivityResultValueRules.IsValidFieldValue(property.PropertyType, property.Options, field.Value, old?.Value))
                {
                    if (!allowHistoricalInvalidPhone && property.PropertyType == "phoneNumber")
                        throw new ActivityResultPhoneException(field.FieldId);
                    if (!allowHistoricalInvalidPhone || property.PropertyType != "phoneNumber" || field.Value is not { ValueKind: JsonValueKind.String })
                        throw new ArgumentException("El valor del campo no es válido.", nameof(values));
                    invalidHistoricalPhone = true;
                    invalidField = true;
                }
                if (property.IsRequiredForCompletion && (invalidField || !ActivityResultValueRules.IsPresent(field.Value))) missing.Add(field.FieldId);
            }
            else
            {
                var local = localFields[field.FieldId];
                if (!ActivityResultValueRules.IsValidFieldValue(local.PropertyType, null, field.Value, old?.Value))
                    throw new ArgumentException("El valor del campo no es válido.", nameof(values));
                if (local.IsRequiredForCompletion && !ActivityResultValueRules.IsPresent(field.Value)) missing.Add(field.FieldId);
            }
        }
        var modules = values.Modules.Where(item => item.Value is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) })
            .ToDictionary(item => item.ModuleId, item => item.Value!.Value);
        var state = EvaluateCriterion(configuration.Criterion, values.CriterionValue, template.Modules, modules);
        return new(state, missing, state == "passed" && missing.Count == 0 && !invalidHistoricalPhone);
    }
    /// <summary>La completitud exige criterio aprobado y todos los campos requeridos presentes.</summary>
    public static bool IsComplete(string criterionState, IEnumerable<bool> requiredFieldsPresent)
    {
        ArgumentNullException.ThrowIfNull(requiredFieldsPresent);
        return criterionState == "passed" && requiredFieldsPresent.All(present => present);
    }
}
