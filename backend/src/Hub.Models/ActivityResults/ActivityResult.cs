using System.Text.Json;

namespace Hub.Models.ActivityResults;

/// <summary>Resultado vigente asociado a una única asignación.</summary>
public sealed class ActivityResult
{
    public ActivityResult(Guid id, Guid assignmentId, Guid version, string values)
    {
        if (id == Guid.Empty || assignmentId == Guid.Empty || version == Guid.Empty)
            throw new ArgumentException("Los identificadores del resultado son obligatorios.");
        ValidateValues(values);
        Id = id;
        AssignmentId = assignmentId;
        Version = version;
        Values = values;
    }

    public Guid Id { get; }
    public Guid AssignmentId { get; }
    public Guid Version { get; private set; }
    public string Values { get; private set; }

    /// <summary>Reemplaza el documento validado y su versión; la persistencia conserva la revisión en la misma transacción.</summary>
    public void Replace(Guid nextVersion, string values)
    {
        if (nextVersion == Guid.Empty || nextVersion == Version) throw new ArgumentException("La nueva versión es inválida.", nameof(nextVersion));
        ValidateValues(values);
        Version = nextVersion;
        Values = values;
    }

    internal static void ValidateValues(string values)
    {
        if (string.IsNullOrWhiteSpace(values)) throw new ArgumentException("Los valores son obligatorios.", nameof(values));
        try
        {
            using var json = JsonDocument.Parse(values);
            if (json.RootElement.ValueKind != JsonValueKind.Object) throw new ArgumentException("Los valores deben ser un objeto.", nameof(values));
        }
        catch (JsonException ex) { throw new ArgumentException("Los valores no son JSON válido.", nameof(values), ex); }
    }
}