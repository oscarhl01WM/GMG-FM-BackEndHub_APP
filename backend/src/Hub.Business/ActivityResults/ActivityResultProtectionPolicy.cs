using System.Text.Json;

namespace Hub.Business.ActivityResults;

/// <summary>Exige intención explícita para modificar datos incluidos en un envío confirmado.</summary>
public static class ActivityResultProtectionPolicy
{
    public static bool CanApply(Guid assignmentId, SyncEvidenceReadResult read, ActivityResultValues previous,
        ActivityResultValues proposed, bool correctionConfirmed)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(proposed);
        if (assignmentId == Guid.Empty || read.Status == SyncEvidenceStatus.Unavailable)
            throw new InvalidOperationException("La evidencia de envío no está disponible.");
        if (read.HasTemporaryProtection)
        {
            var temporaryOldModules = previous.Modules.ToDictionary(item => item.ModuleId);
            var temporaryNewModules = proposed.Modules.ToDictionary(item => item.ModuleId);
            var temporaryOldFields = previous.Fields.ToDictionary(item => item.FieldId);
            var temporaryNewFields = proposed.Fields.ToDictionary(item => item.FieldId);
            if (!temporaryOldModules.Keys.ToHashSet().SetEquals(temporaryNewModules.Keys) || !temporaryOldFields.Keys.ToHashSet().SetEquals(temporaryNewFields.Keys) ||
                read.TemporaryProtectedFieldIds.Any(id => !temporaryOldFields.ContainsKey(id)))
                throw new InvalidOperationException("La protección temporal no coincide con la asignación.");
            if (!Equal(previous.CriterionValue, proposed.CriterionValue) ||
                temporaryOldModules.Any(pair => !Equal(pair.Value.Value, temporaryNewModules[pair.Key].Value)) ||
                read.TemporaryProtectedFieldIds.Any(id => !Equal(temporaryOldFields[id].Value, temporaryNewFields[id].Value))) return false;
        }
        if (read.Status == SyncEvidenceStatus.AuthoritativeAbsent) return true;
        var evidence = read.Evidence;
        if (read.Status != SyncEvidenceStatus.Confirmed || evidence is null || !evidence.Success || evidence.AssignmentId != assignmentId ||
            evidence.SentFieldIds is null || evidence.SentFieldIds.Any(id => id == Guid.Empty) ||
            evidence.SentFieldIds.Distinct().Count() != evidence.SentFieldIds.Count)
            throw new InvalidOperationException("La evidencia de envío no es válida.");
        var oldModules = previous.Modules.ToDictionary(item => item.ModuleId);
        var newModules = proposed.Modules.ToDictionary(item => item.ModuleId);
        var oldFields = previous.Fields.ToDictionary(item => item.FieldId);
        var newFields = proposed.Fields.ToDictionary(item => item.FieldId);
        if (!oldModules.Keys.ToHashSet().SetEquals(newModules.Keys) || !oldFields.Keys.ToHashSet().SetEquals(newFields.Keys) ||
            evidence.SentFieldIds.Any(id => !oldFields.ContainsKey(id)))
            throw new InvalidOperationException("La evidencia no coincide con los valores de la asignación.");
        var changed = !Equal(previous.CriterionValue, proposed.CriterionValue) ||
            oldModules.Any(pair => !Equal(pair.Value.Value, newModules[pair.Key].Value)) ||
            evidence.SentFieldIds.Any(id => !Equal(oldFields[id].Value, newFields[id].Value));
        return !changed || correctionConfirmed;
    }

    private static bool Equal(JsonElement? left, JsonElement? right)
    {
        var leftEmpty = left is null || left.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined;
        var rightEmpty = right is null || right.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined;
        return leftEmpty || rightEmpty ? leftEmpty == rightEmpty : JsonElement.DeepEquals(left!.Value, right!.Value);
    }
}
