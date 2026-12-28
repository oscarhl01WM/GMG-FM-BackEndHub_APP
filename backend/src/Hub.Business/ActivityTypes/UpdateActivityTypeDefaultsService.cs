using System.Text.Json;
using Hub.Business.Activities;

namespace Hub.Business.ActivityTypes;

public enum ActivityTypeDefaultsResult { Saved, NotFound, Invalid, Conflict }

/// <summary>Guarda predeterminados sin modificar actividades ya creadas.</summary>
public sealed class UpdateActivityTypeDefaultsService(IActivityTypeRepository repository)
{
    public async Task<ActivityTypeDefaultsResult> UpdateAsync(Guid id, byte[] expectedVersion,
        IReadOnlyList<ActivityCriterion>? criteria, string? companyInternalName, CancellationToken cancellationToken)
    {
        if (!ActivityCriteriaRules.IsValid(criteria)) return ActivityTypeDefaultsResult.Invalid;
        var type = await repository.FindByIdAsync(id, cancellationToken);
        if (type is null) return ActivityTypeDefaultsResult.NotFound;
        if (!type.Version.SequenceEqual(expectedVersion)) return ActivityTypeDefaultsResult.Conflict;
        type.UpdateDefaults(JsonSerializer.Serialize(criteria, new JsonSerializerOptions(JsonSerializerDefaults.Web)), companyInternalName);
        var result = await repository.UpdateAsync(type, expectedVersion, cancellationToken);
        return result == ActivityTypeWriteResult.Saved ? ActivityTypeDefaultsResult.Saved : ActivityTypeDefaultsResult.Conflict;
    }
}
