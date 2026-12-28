using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.ComponentModel.DataAnnotations.Schema;

namespace Hub.Models.Activities;

/// <summary>Actividad local y copia de la configuración vigente del tipo al incorporarse.</summary>
public sealed class CatalogActivity
{
    private CatalogActivity() { }

    public CatalogActivity(Guid id, Guid typeId, string sourceValue, string name, bool available,
        string specialProperties, string criteria, Guid actorId, DateTimeOffset now)
    {
        if (id == Guid.Empty || typeId == Guid.Empty || actorId == Guid.Empty)
            throw new ArgumentException("Los identificadores son obligatorios.");
        ArgumentNullException.ThrowIfNull(sourceValue);
        ArgumentNullException.ThrowIfNull(name);
        ValidateArray(specialProperties);
        ValidateArray(criteria);
        Id = id;
        TypeId = typeId;
        SourceValue = sourceValue;
        SourceValueHash = SourceHash(sourceValue);
        Name = name;
        AvailableForSelection = available;
        SpecialProperties = specialProperties;
        Criteria = criteria;
        CreatedBy = actorId;
        CreatedAt = now.ToUniversalTime();
    }

    public Guid Id { get; private set; }
    public Guid TypeId { get; private set; }
    public string SourceValue { get; private set; } = null!;
    public byte[] SourceValueHash { get; private set; } = null!;
    public string Name { get; private set; } = null!;
    public bool AvailableForSelection { get; private set; }
    public string ActivityTemplate { get; private set; } = "{\"schemaVersion\":1,\"specialProperties\":[],\"modules\":[],\"localFields\":[]}";
    [NotMapped]
    public string SpecialProperties
    {
        get => JsonNode.Parse(ActivityTemplate)?["specialProperties"]?.ToJsonString() ?? throw new InvalidOperationException("La plantilla no es válida.");
        private set
        {
            var template = JsonNode.Parse(ActivityTemplate) as JsonObject ?? throw new InvalidOperationException("La plantilla no es válida.");
            template["specialProperties"] = JsonNode.Parse(value);
            ActivityTemplate = template.ToJsonString();
        }
    }

    /// <summary>Actualiza una plantilla de actividad previamente validada.</summary>
    public void UpdateTemplate(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object) throw new ArgumentException("La plantilla no es válida.", nameof(json));
        ActivityTemplate = json;
    }
    public string Criteria { get; private set; } = "[]";
    public Guid CreatedBy { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public Guid? LastEditedBy { get; private set; }
    public DateTimeOffset? LastEditedAt { get; private set; }
    public byte[] Version { get; private set; } = [];

    /// <summary>La huella permite indexar valores exactos sin depender de la colación SQL.</summary>
    public static byte[] SourceHash(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return SHA256.HashData(Encoding.Unicode.GetBytes(value));
    }

    /// <summary>Una actualización de origen nunca reemplaza la configuración local.</summary>
    public bool ApplySource(string name, bool available, Guid actorId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (actorId == Guid.Empty) throw new ArgumentException("El usuario es obligatorio.", nameof(actorId));
        if (Name == name && AvailableForSelection == available) return false;
        Name = name;
        AvailableForSelection = available;
        LastEditedBy = actorId;
        LastEditedAt = now.ToUniversalTime();
        return true;
    }

    /// <summary>Guarda una sobrescritura local sin modificar el tipo ni los datos de origen.</summary>
    public bool UpdateConfiguration(string specialProperties, string criteria,
        Guid actorId, DateTimeOffset now)
    {
        if (actorId == Guid.Empty) throw new ArgumentException("El usuario es obligatorio.", nameof(actorId));
        ValidateArray(specialProperties);
        ValidateArray(criteria);
        if (SpecialProperties == specialProperties && Criteria == criteria)
            return false;
        SpecialProperties = specialProperties;
        Criteria = criteria;
        LastEditedBy = actorId;
        LastEditedAt = now.ToUniversalTime();
        return true;
    }

    /// <summary>Guarda plantilla y criterio en un solo cambio de auditoría.</summary>
    public bool UpdateActivityConfiguration(string template, string criteria, Guid actorId, DateTimeOffset now)
    {
        if (actorId == Guid.Empty) throw new ArgumentException("El usuario es obligatorio.", nameof(actorId));
        ValidateArray(criteria);
        if (ActivityTemplate == template && Criteria == criteria) return false;
        UpdateTemplate(template);
        Criteria = criteria;
        LastEditedBy = actorId;
        LastEditedAt = now.ToUniversalTime();
        return true;
    }

    private static void ValidateArray(string value)
    {
        try
        {
            using var document = JsonDocument.Parse(value);
            if (document.RootElement.ValueKind != JsonValueKind.Array) throw new ArgumentException("Se requiere una lista JSON.");
        }
        catch (JsonException error) { throw new ArgumentException("Se requiere una lista JSON válida.", error); }
    }
}
