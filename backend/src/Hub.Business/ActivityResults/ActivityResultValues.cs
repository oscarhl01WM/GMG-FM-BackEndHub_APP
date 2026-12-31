using System.Text.Json;
using System.Text.Json.Serialization;

namespace Hub.Business.ActivityResults;

/// <summary>Valores completos de una asignación, identificados por el snapshot.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ActivityResultValues([property: JsonRequired] JsonElement? CriterionValue,
    [property: JsonRequired] IReadOnlyList<ActivityModuleValue> Modules, [property: JsonRequired] IReadOnlyList<ActivityFieldValue> Fields);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ActivityModuleValue([property: JsonRequired] Guid ModuleId, [property: JsonRequired] JsonElement? Value);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ActivityFieldValue([property: JsonRequired] Guid FieldId, [property: JsonRequired] JsonElement? Value);
/// <summary>Identifica un campo telefónico inválido sin incluir su valor.</summary>
public sealed class ActivityResultPhoneException(Guid fieldId) : ArgumentException("El teléfono no es válido.")
{
    public Guid FieldId { get; } = fieldId;
}
public sealed record ActivityResultEvaluation(string CriterionState, IReadOnlyList<Guid> MissingRequiredFieldIds, bool WouldComplete)
{
    public bool CanRequestSend { get; init; }
}
