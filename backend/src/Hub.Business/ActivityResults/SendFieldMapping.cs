using System.Text.Json;

namespace Hub.Business.ActivityResults;

/// <summary>Identidad interna de origen validada frente a la asignación y su procedencia.</summary>
public sealed record VerifiedPrincipalMapping(string InternalName, string PropertyType, string SourceValue);
public sealed record PreparedSendField(Guid? FieldId, string InternalName, string PropertyType,
    bool IsRequiredForCompletion, JsonElement Value);

/// <summary>Prepara campos desde el snapshot, sin deducir destinos a partir de etiquetas.</summary>
public static class SendFieldMapping
{
    public static bool Equivalent(IReadOnlyList<PreparedSendField> first, IReadOnlyList<PreparedSendField> second) =>
        first.Count == second.Count && first.Zip(second).All(pair => pair.First.FieldId == pair.Second.FieldId &&
            pair.First.InternalName == pair.Second.InternalName && pair.First.PropertyType == pair.Second.PropertyType &&
            pair.First.IsRequiredForCompletion == pair.Second.IsRequiredForCompletion && JsonElement.DeepEquals(pair.First.Value, pair.Second.Value));

    /// <summary>No infiere correspondencias para snapshots históricos sin origen verificable.</summary>
    public static VerifiedPrincipalMapping? ReadPrincipalSource(string snapshot)
    {
        try
        {
            using var json = JsonDocument.Parse(snapshot);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("principalSource", out var source) ||
                source.ValueKind != JsonValueKind.Object || !ReadString(source, "internalName", out var name) ||
                !ReadString(source, "propertyType", out var type) || !ReadString(source, "sourceValue", out var value) ||
                type is not ("select" or "multiSelect") || (type == "multiSelect" && value.Contains(';'))) return null;
            return new(name, type, value);
        }
        catch (JsonException) { return null; }
    }

    private static bool ReadString(JsonElement source, string key, out string value)
    {
        value = "";
        if (!source.TryGetProperty(key, out var item) || item.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(item.GetString()))
            return false;
        value = item.GetString()!;
        return true;
    }

    public static IReadOnlyList<PreparedSendField> Prepare(AssignmentResultConfiguration configuration,
        ActivityResultValues values, VerifiedPrincipalMapping? principal)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(values);
        if (principal is null || string.IsNullOrWhiteSpace(principal.InternalName) || string.IsNullOrEmpty(principal.SourceValue) ||
            principal.PropertyType is not ("select" or "multiSelect") ||
            (principal.PropertyType == "multiSelect" && principal.SourceValue.Contains(';')))
            throw new ArgumentException("No hay una correspondencia de origen verificable.", nameof(principal));
        if (!ActivityResultEvaluator.Evaluate(configuration, values, values).WouldComplete)
            throw new ArgumentException("La actividad no está completa.", nameof(values));

        var sourceValue = principal.PropertyType == "multiSelect"
            ? JsonSerializer.SerializeToElement(new[] { principal.SourceValue })
            : JsonSerializer.SerializeToElement(principal.SourceValue);
        var fields = new List<PreparedSendField>
        {
            new(null, principal.InternalName, principal.PropertyType, true, sourceValue)
        };
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { principal.InternalName };
        var captured = values.Fields.ToDictionary(field => field.FieldId);
        foreach (var property in configuration.Template.SpecialProperties)
        {
            if (property.IsLocal) continue;
            if (string.IsNullOrWhiteSpace(property.InternalName) || !names.Add(property.InternalName))
                throw new ArgumentException("La correspondencia de las propiedades es inválida.", nameof(configuration));
            var value = captured[property.Id].Value;
            if (!ActivityResultValueRules.IsPresent(value)) continue;
            fields.Add(new(property.Id, property.InternalName, property.PropertyType, property.IsRequiredForCompletion, value!.Value.Clone()));
        }
        return fields;
    }
}
