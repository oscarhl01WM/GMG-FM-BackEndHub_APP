using Hub.Business.ActivityResults;
using Hub.Business.ActivityTypes;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hub.Repositories.ActivityResults;

/// <summary>Comprueba que el snapshot aún corresponda a las propiedades vinculadas del tipo.</summary>
public sealed class ConfiguredActivitySendMappingApproval(HubDbContext db) : IActivitySendMappingApproval
{
    public async Task<bool> IsApprovedAsync(Guid activityTypeId, IReadOnlyList<PreparedSendField> fields, CancellationToken token)
    {
        if (activityTypeId == Guid.Empty || fields is null || fields.Count == 0 || fields.Any(field => field is null) ||
            fields.Count(field => field.FieldId is null) != 1 ||
            fields.Select(field => field.InternalName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != fields.Count) return false;
        var type = await db.ActivityTypes.AsNoTracking().SingleOrDefaultAsync(item => item.Id == activityTypeId, token);
        if (type is null) return false;
        var principal = fields.Single(field => field.FieldId is null);
        if (principal.InternalName != type.InternalName || principal.PropertyType != type.PropertyType) return false;
        try
        {
            var properties = ActivityTypeQueryService.ReadSpecialProperties(type.SpecialProperties).ToDictionary(item => item.Id);
            foreach (var field in fields.Where(item => item.FieldId.HasValue))
            {
                if (!properties.TryGetValue(field.FieldId!.Value, out var property) || property.IsLocal ||
                    property.InternalName != field.InternalName || property.PropertyType != field.PropertyType ||
                    !ActivityResultValueRules.IsValidFieldValue(property.PropertyType, property.Options, field.Value, field.Value)) return false;
            }
            return true;
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException) { return false; }
    }
}
