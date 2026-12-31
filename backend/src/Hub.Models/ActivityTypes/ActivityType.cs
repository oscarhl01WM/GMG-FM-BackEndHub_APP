using System.Text.Json;
using System.Text.Json.Nodes;
using System.ComponentModel.DataAnnotations.Schema;

namespace Hub.Models.ActivityTypes;

/// <summary>Configuración local de un tipo basada en una propiedad de negocio de HubSpot.</summary>
public sealed class ActivityType
{
    // La clave cabe en un índice único de SQL Server con Unicode.
    public const int MaxNormalizedNameLength = 450;
    private static readonly HashSet<string> SupportedPropertyTypes =
        ["multiSelect", "select", "text", "textarea", "phoneNumber", "number"];

    private ActivityType() { }

    public ActivityType(Guid id, string name, string internalName, string propertyType,
        IReadOnlyList<SpecialProperty>? specialProperties = null)
    {
        if (id == Guid.Empty) throw new ArgumentException("El identificador es obligatorio.", nameof(id));
        var normalizedName = NormalizeName(name);
        var normalizedInternalName = NormalizeName(internalName);
        if (!IsSupportedPropertyType(propertyType))
            throw new ArgumentException("El tipo de propiedad no está soportado.", nameof(propertyType));

        Id = id;
        Name = name;
        InternalName = internalName;
        PropertyType = propertyType;
        NormalizedName = normalizedName;
        NormalizedInternalName = normalizedInternalName;
        if (specialProperties is { Count: > 0 }) SpecialProperties = JsonSerializer.Serialize(specialProperties);
    }

    public Guid Id { get; private set; }
    public string Name { get; private set; } = null!;
    public bool IsNameCustomized { get; private set; }
    public string? Description { get; private set; }
    public string InternalName { get; private set; } = null!;
    public string PropertyType { get; private set; } = null!;
    public string NormalizedName { get; private set; } = null!;
    public string NormalizedInternalName { get; private set; } = null!;
    public string TypeTemplate { get; private set; } = "{\"schemaVersion\":1,\"specialProperties\":[]}";
    public bool IsPlaceholder { get; private set; }
    [NotMapped]
    public string SpecialProperties
    {
        get => JsonNode.Parse(TypeTemplate)?["specialProperties"]?.ToJsonString() ?? throw new InvalidOperationException("La plantilla no es válida.");
        private set
        {
            var template = JsonNode.Parse(TypeTemplate) as JsonObject ?? throw new InvalidOperationException("La plantilla no es válida.");
            template["specialProperties"] = JsonNode.Parse(value);
            TypeTemplate = template.ToJsonString();
        }
    }

    /// <summary>Actualiza la indicación de uso futuro en rutas.</summary>
    public void UpdatePlaceholder(bool value) => IsPlaceholder = value;
    /// <summary>Conserva la procedencia del nombre definido durante la creación.</summary>
    public void SetNameCustomized(bool value) => IsNameCustomized = value;
    /// <summary>Actualiza la descripción opcional del tipo.</summary>
    public void UpdateDescription(string? value)
    {
        if (value is { Length: > 250 }) throw new ArgumentException("La descripción supera 250 caracteres.", nameof(value));
        Description = value;
    }
    public string DefaultCriteria { get; private set; } = "[]";
    public long ActivitySyncGeneration { get; private set; }
    public byte[] Version { get; private set; } = [];

    /// <summary>Actualiza el nombre visible y su clave para sincronizar metadatos.</summary>
    public void UpdateName(string name)
    {
        NormalizedName = NormalizeName(name);
        Name = name;
    }

    /// <summary>Reemplaza el JSON después de preservar las propiedades no modificadas.</summary>
    public void UpdateSpecialProperties(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            throw new ArgumentException("La configuración de propiedades debe ser una lista JSON.", nameof(json));
        SpecialProperties = json;
    }


    /// <summary>Conserva el criterio para actividades nuevas.</summary>
    public void UpdateDefaults(string criteria)
    {
        using var document = JsonDocument.Parse(criteria);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            throw new ArgumentException("Los criterios deben ser una lista JSON.", nameof(criteria));
        DefaultCriteria = criteria;
    }

    /// <summary>Solo los tipos acordados pueden configurar un tipo de actividad.</summary>
    public static bool IsSupportedPropertyType(string? propertyType) =>
        propertyType is not null && SupportedPropertyTypes.Contains(propertyType);

    /// <summary>La clave conserva acentos y espacios interiores; SQL debe verificar la misma igualdad.</summary>
    public static string NormalizeName(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        var normalized = value.Trim().ToUpperInvariant();
        if (normalized.Length > MaxNormalizedNameLength)
            throw new ArgumentException("El nombre supera el tamaño permitido.", nameof(value));
        return normalized;
    }
}
