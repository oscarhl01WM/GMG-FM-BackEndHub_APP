using System.Text.Json;
using Hub.Business.ActivityResults;
using Hub.Repositories.Persistence;

namespace Hub.Repositories.ActivityResults;

/// <summary>Comprueba que la evidencia corresponda a los campos congelados y a la versión aceptada.</summary>
public static class ActivitySendEvidenceValidation
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static Guid[]? ReadFieldIds(ActivitySendRequestRow? request, ActivitySendEvidenceRow? evidence)
    {
        if (request is null || evidence is null || request.OperationId == Guid.Empty || request.AssignmentId == Guid.Empty ||
            request.ResultVersion == Guid.Empty || request.OperationId != evidence.OperationId || request.AssignmentId != evidence.AssignmentId ||
            request.ResultVersion != evidence.ResultVersion || request.State != evidence.Kind ||
            evidence.Kind is not ("confirmed" or "already_present") || evidence.RecordedAtUtc == default) return null;
        try
        {
            var fields = JsonSerializer.Deserialize<PreparedSendField[]>(request.FrozenFields, JsonOptions);
            var ids = JsonSerializer.Deserialize<Guid[]>(evidence.FieldIdsJson, JsonOptions);
            if (fields is not { Length: > 0 } || ids is null || fields.Any(field => field is null || string.IsNullOrWhiteSpace(field.InternalName) ||
                    field.PropertyType is not ("select" or "multiSelect" or "text" or "textarea" or "phoneNumber" or "number") ||
                    !ActivityResultValueRules.IsPresent(field.Value)) ||
                fields.Count(field => field.FieldId is null) != 1 || ids.Any(id => id == Guid.Empty) || ids.Distinct().Count() != ids.Length ||
                fields.Select(field => field.InternalName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != fields.Length) return null;
            var possible = fields.Where(field => field.FieldId.HasValue).Select(field => field.FieldId!.Value).ToArray();
            if (possible.Any(id => id == Guid.Empty) || possible.Distinct().Count() != possible.Length || ids.Any(id => !possible.Contains(id))) return null;
            if (evidence.Kind == "already_present" && (fields.Any(field => field.PropertyType != "multiSelect") || !ids.ToHashSet().SetEquals(possible))) return null;
            return ids;
        }
        catch (Exception error) when (error is JsonException or ArgumentException) { return null; }
    }
}
