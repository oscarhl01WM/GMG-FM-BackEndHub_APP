using System.Text.Json;
using Hub.Business.ActivityTypes;

namespace Hub.Business.Activities;

/// <summary>Valida la estructura y los límites editables de una plantilla de actividad.</summary>
public static class ActivityTemplateRules
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static ActivityTemplateView Read(string json) =>
        JsonSerializer.Deserialize<ActivityTemplateView>(json, JsonOptions) ?? throw new InvalidOperationException("Plantilla inválida.");

    public static bool IsValid(ActivityTemplateView? value, ActivityCriterion? criterion, string previousProperties)
    {
        if (value is not { SchemaVersion: 1, SpecialProperties: not null, Modules: not null, LocalFields: not null } ||
            !ActivityCriteriaRules.IsValidForActivity(criterion) ||
            (criterion!.Kind == "modules" && value.Modules.Count == 0) ||
            (criterion.Kind != "modules" && value.Modules.Count != 0)) return false;
        if (!ActivityConfigurationRules.IsValid(previousProperties, JsonSerializer.Serialize(value.SpecialProperties, JsonOptions))) return false;
        var ids = new HashSet<Guid>(value.SpecialProperties.Select(property => property.Id));
        foreach (var module in value.Modules)
            if (module is null || module.Id == Guid.Empty || !ids.Add(module.Id) || string.IsNullOrWhiteSpace(module.Name) ||
                !ActivityCriteriaRules.IsValidForModule(module.Criterion)) return false;
        foreach (var field in value.LocalFields)
            if (field is null || field.Id == Guid.Empty || !ids.Add(field.Id) || string.IsNullOrWhiteSpace(field.Name) || field.PropertyType != "text") return false;
        return true;
    }
}
