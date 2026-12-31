using System.Text.Json;
using Hub.Models.ActivityTypes;
using Hub.Business.Activities;

namespace Hub.Business.ActivityTypes;

public sealed record ActivityTypeSummary(Guid Id, string Name, string InternalName, string PropertyType);
public sealed record ActivityOptionView(string Value, string Label, bool Hidden);
public sealed record SpecialPropertyView(Guid Id, string Name, string PropertyType, bool IsLocal,
    bool IsRequiredForCompletion, string? InternalName, IReadOnlyList<ActivityOptionView>? Options, bool IsNameCustomized = false);
public sealed record ActivityTypeTemplateView(int SchemaVersion, IReadOnlyList<SpecialPropertyView> SpecialProperties);
public sealed record ActivityTypeDetail(Guid Id, string Name, string InternalName, string PropertyType,
    IReadOnlyList<SpecialPropertyView> SpecialProperties, IReadOnlyList<ActivityCriterion> DefaultCriteria,
    string Version, bool IsPlaceholder = false, string? Description = null)
{
    public ActivityCriterion? DefaultCriterion => DefaultCriteria.FirstOrDefault();
    public ActivityTypeTemplateView TypeTemplate => new(1, SpecialProperties);
}

/// <summary>Proyecta los tipos persistidos a contratos de consulta sin exponer entidades internas.</summary>
public sealed class ActivityTypeQueryService(IActivityTypeRepository repository)
{
    public async Task<IReadOnlyList<ActivityTypeSummary>> ListAsync(CancellationToken cancellationToken)
    {
        var items = await repository.ListAsync(cancellationToken);
        return items.Select(item => new ActivityTypeSummary(item.Id, item.Name, item.InternalName, item.PropertyType)).ToArray();
    }

    public async Task<ActivityTypeDetail?> FindAsync(Guid id, CancellationToken cancellationToken)
    {
        var item = await repository.FindByIdAsync(id, cancellationToken);
        return item is null ? null : new(item.Id, item.Name, item.InternalName, item.PropertyType,
            ReadSpecialProperties(item.SpecialProperties), ReadCriteria(item.DefaultCriteria),
            Convert.ToBase64String(item.Version), item.IsPlaceholder, item.Description);
    }

    public static IReadOnlyList<ActivityCriterion> ReadCriteria(string json)
    {
        try
        {
            var result = JsonSerializer.Deserialize<List<ActivityCriterion>>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            if (!ActivityCriteriaRules.IsValid(result)) throw InvalidConfiguration();
            return result!;
        }
        catch (JsonException) { throw InvalidConfiguration(); }
    }

    public static IReadOnlyList<SpecialPropertyView> ReadSpecialProperties(string json, bool allowActivityLocalSelections = false)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array) throw InvalidConfiguration();
            var result = new List<SpecialPropertyView>();
            var ids = new HashSet<Guid>();
            foreach (var entry in document.RootElement.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object ||
                    !Guid.TryParse(ReadString(entry, "id", true), out var id) || id == Guid.Empty || !ids.Add(id))
                    throw InvalidConfiguration();
                var name = ReadString(entry, "name", true);
                var type = ReadString(entry, "propertyType", true);
                var isLocal = ReadBoolean(entry, "isLocal");
                var isRequired = ReadBoolean(entry, "isRequiredForCompletion");
                if (!ActivityType.IsSupportedPropertyType(type) || (isLocal && type is not ("text" or "textarea" or "phoneNumber") &&
                    !(allowActivityLocalSelections && type is "select" or "multiSelect")))
                    throw InvalidConfiguration();

                string? internalName = null;
                if (entry.TryGetProperty("internalName", out var remoteName) && remoteName.ValueKind != JsonValueKind.Null)
                    internalName = ReadString(entry, "internalName", true);
                if (!isLocal && string.IsNullOrWhiteSpace(internalName)) throw InvalidConfiguration();

                IReadOnlyList<ActivityOptionView>? options = null;
                if (entry.TryGetProperty("options", out var values) && values.ValueKind != JsonValueKind.Null)
                {
                    if (values.ValueKind != JsonValueKind.Array) throw InvalidConfiguration();
                    var mapped = new List<ActivityOptionView>();
                    var seenValues = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var option in values.EnumerateArray())
                    {
                        if (option.ValueKind != JsonValueKind.Object) throw InvalidConfiguration();
                        var value = ReadString(option, "value", false);
                        if (!seenValues.Add(value)) throw InvalidConfiguration();
                        mapped.Add(new(value, ReadString(option, "label", false), ReadBoolean(option, "hidden")));
                    }
                    options = mapped;
                }
                if ((type is "select" or "multiSelect") && options is null) throw InvalidConfiguration();
                var customized = entry.TryGetProperty("isNameCustomized", out var custom) && custom.ValueKind switch
                {
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    _ => throw InvalidConfiguration()
                };
                result.Add(new(id, name, type, isLocal, isRequired, internalName, options, customized));
            }
            return result;
        }
        catch (JsonException) { throw InvalidConfiguration(); }
    }

    private static string ReadString(JsonElement value, string name, bool requireContent)
    {
        if (!value.TryGetProperty(name, out var field) || field.ValueKind != JsonValueKind.String) throw InvalidConfiguration();
        var result = field.GetString();
        if (result is null || (requireContent && string.IsNullOrWhiteSpace(result))) throw InvalidConfiguration();
        return result;
    }

    private static bool ReadBoolean(JsonElement value, string name)
    {
        if (!value.TryGetProperty(name, out var field)) throw InvalidConfiguration();
        return field.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw InvalidConfiguration()
        };
    }

    private static InvalidOperationException InvalidConfiguration() => new("La configuración del tipo de actividad no es válida.");
}
