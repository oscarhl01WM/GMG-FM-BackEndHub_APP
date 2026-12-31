using Hub.Models.ActivityTypes;
using Hub.Business.Activities;
using System.Text.Json;

namespace Hub.Business.ActivityTypes;

public enum ActivityTypeCreateStatus
{
    Created, InvalidInput, NotFound, Unsupported, InvalidResponse, Unavailable,
    DuplicateType, DuplicateRemoteProperty, Conflict
}

public sealed record ActivityTypeCreateResult(ActivityTypeCreateStatus Status, ActivityType? ActivityType = null);

/// <summary>Crea tipos usando metadatos nuevamente verificados y reservas remotas.</summary>
public sealed class CreateActivityTypeService(IActivityTypePropertyReader reader, IActivityTypeRepository repository)
{
    public async Task<PropertyLookupResult> FindPropertyAsync(string? internalName, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(internalName) || internalName.Trim().Length > ActivityType.MaxNormalizedNameLength)
            return new(PropertyLookupStatus.InvalidInput, null);
        var result = await reader.FindAsync(internalName.Trim(), cancellationToken);
        if (result.Status != PropertyLookupStatus.Found) return new(result.Status, null);
        var property = result.Property;
        if (property is null || string.IsNullOrWhiteSpace(property.Name) || string.IsNullOrWhiteSpace(property.InternalName))
            return new(PropertyLookupStatus.InvalidResponse, null);
        if (property.Name.Trim().ToUpperInvariant().Length > ActivityType.MaxNormalizedNameLength ||
            property.InternalName.Trim().ToUpperInvariant().Length > ActivityType.MaxNormalizedNameLength)
            return new(PropertyLookupStatus.InvalidResponse, null);
        if (!ActivityType.IsSupportedPropertyType(property.PropertyType)) return new(PropertyLookupStatus.Unsupported, null);
        return result;
    }

    public async Task<ActivityTypeCreateResult> CreateAsync(CreateActivityTypeRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var properties = request.TypeTemplate?.SpecialProperties ?? request.SpecialProperties;
        if (properties is null || request.TypeTemplate is { SchemaVersion: not 1 } ||
            request.TypeTemplate is { SpecialProperties: null } ||
            !ValidCustomName(request.CustomName) || request.Description is { Length: > 250 } ||
            (request.DefaultCriterion is not null && !ActivityCriteriaRules.IsValidForActivity(request.DefaultCriterion)))
            return new(ActivityTypeCreateStatus.InvalidInput);
        foreach (var special in properties)
        {
            if (special is null || special.IsLocal is null || special.IsRequiredForCompletion is null ||
                !ValidCustomName(special.CustomName) ||
                (special.IsLocal == true && (special.CustomName is not null || string.IsNullOrWhiteSpace(special.Name) || special.PropertyType is not ("text" or "textarea" or "phoneNumber"))) ||
                (special.IsLocal == false && string.IsNullOrWhiteSpace(special.InternalName)))
                return new(ActivityTypeCreateStatus.InvalidInput);
        }
        var lookup = await FindPropertyAsync(request.InternalName, cancellationToken);
        if (lookup.Status != PropertyLookupStatus.Found)
            return new(MapLookupFailure(lookup.Status));

        var specialProperties = new List<SpecialProperty>();
        var reservations = new List<string>();
        var reservedKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var special in properties)
        {
            var required = special.IsRequiredForCompletion!.Value;
            if (special.IsLocal == true)
            {
                specialProperties.Add(new SpecialProperty(Guid.NewGuid(), special.Name!, special.PropertyType!,
                    true, required, null, null));
                continue;
            }

            var remote = await FindPropertyAsync(special.InternalName, cancellationToken);
            if (remote.Status != PropertyLookupStatus.Found) return new(MapLookupFailure(remote.Status));
            var metadata = remote.Property!;
            if (metadata.PropertyType is "select" or "multiSelect" && metadata.Options is null)
                return new(ActivityTypeCreateStatus.InvalidResponse);
            if (!reservedKeys.Add(ActivityType.NormalizeName(metadata.InternalName)))
                return new(ActivityTypeCreateStatus.DuplicateRemoteProperty);
            reservations.Add(metadata.InternalName);
            specialProperties.Add(new SpecialProperty(Guid.NewGuid(), special.CustomName?.Trim() ?? metadata.Name, metadata.PropertyType,
                false, required, metadata.InternalName, metadata.Options, special.CustomName is not null));
        }

        var property = lookup.Property!;
        var item = new ActivityType(Guid.NewGuid(), request.CustomName?.Trim() ?? property.Name, property.InternalName, property.PropertyType, specialProperties);
        item.SetNameCustomized(request.CustomName is not null);
        item.UpdateDescription(request.Description);
        item.UpdateDefaults(JsonSerializer.Serialize(request.DefaultCriterion is null ? Array.Empty<ActivityCriterion>() : [request.DefaultCriterion], new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        item.UpdatePlaceholder(request.IsPlaceholder);
        var saved = await repository.CreateAsync(item, reservations, cancellationToken);
        return saved switch
        {
            ActivityTypeWriteResult.Saved => new(ActivityTypeCreateStatus.Created, item),
            ActivityTypeWriteResult.DuplicateType => new(ActivityTypeCreateStatus.DuplicateType),
            ActivityTypeWriteResult.DuplicateRemoteProperty => new(ActivityTypeCreateStatus.DuplicateRemoteProperty),
            _ => new(ActivityTypeCreateStatus.Conflict)
        };
    }

    /// <summary>Valida la configuración y coordina sus reservas con la versión vigente.</summary>
    public async Task<ActivityTypeCreateStatus> UpdateConfigurationAsync(Guid id, byte[] version,
        TypeTemplateRequest? template, ActivityCriterion? criterion, bool isPlaceholder, CancellationToken cancellationToken, string? description = null)
    {
        if (template is not { SchemaVersion: 1, SpecialProperties: not null } ||
            description is { Length: > 250 } || (criterion is not null && !ActivityCriteriaRules.IsValidForActivity(criterion))) return ActivityTypeCreateStatus.InvalidInput;
        var type = await repository.FindByIdAsync(id, cancellationToken);
        if (type is null) return ActivityTypeCreateStatus.NotFound;
        if (!type.Version.SequenceEqual(version)) return ActivityTypeCreateStatus.Conflict;
        var old = ActivityTypeQueryService.ReadSpecialProperties(type.SpecialProperties).ToDictionary(item => item.Id);
        var properties = new List<SpecialProperty>();
        var reservations = new List<string>();
        var seenIds = new HashSet<Guid>();
        var seenNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var input in template.SpecialProperties)
        {
            if (input is null || input.IsLocal is null || input.IsRequiredForCompletion is null || input.CustomName is not null)
                return ActivityTypeCreateStatus.InvalidInput;
            var propertyId = input.Id ?? Guid.NewGuid();
            if (propertyId == Guid.Empty || !seenIds.Add(propertyId)) return ActivityTypeCreateStatus.InvalidInput;
            if (input.Id is not null && (!old.TryGetValue(propertyId, out var existing) || existing.IsLocal != input.IsLocal))
                return ActivityTypeCreateStatus.InvalidInput;
            if (input.IsLocal.Value)
            {
                if (string.IsNullOrWhiteSpace(input.Name) || input.PropertyType is not ("text" or "textarea" or "phoneNumber") ||
                    (input.Id is not null && old[propertyId].PropertyType != input.PropertyType)) return ActivityTypeCreateStatus.InvalidInput;
                properties.Add(new(propertyId, input.Name.Trim(), input.PropertyType, true, input.IsRequiredForCompletion.Value, null, null));
                continue;
            }
            if (string.IsNullOrWhiteSpace(input.InternalName)) return ActivityTypeCreateStatus.InvalidInput;
            if (input.Id is not null && !string.Equals(old[propertyId].InternalName, input.InternalName, StringComparison.OrdinalIgnoreCase))
                return ActivityTypeCreateStatus.InvalidInput;
            var remote = await FindPropertyAsync(input.InternalName, cancellationToken);
            if (remote.Status != PropertyLookupStatus.Found) return MapLookupFailure(remote.Status);
            var metadata = remote.Property!;
            if (metadata.PropertyType is "select" or "multiSelect" && metadata.Options is null) return ActivityTypeCreateStatus.InvalidResponse;
            if (!seenNames.Add(ActivityType.NormalizeName(metadata.InternalName))) return ActivityTypeCreateStatus.DuplicateRemoteProperty;
            reservations.Add(metadata.InternalName);
            IReadOnlyList<ActivityOption>? options = metadata.Options;
            if (input.Id is not null)
            {
                var previous = old[propertyId];
                if (previous.PropertyType != metadata.PropertyType) return ActivityTypeCreateStatus.Unsupported;
                if (metadata.PropertyType is "select" or "multiSelect")
                {
                    try
                    {
                        options = ReconcileOptions.Apply((previous.Options ?? []).Select(item => new ActivityOption(item.Value, item.Label, item.Hidden)).ToArray(),
                            metadata.Options!.Select(item => new RemoteActivityOption(item.Value, item.Label, item.Hidden)).ToArray(), true);
                    }
                    catch (ArgumentException) { return ActivityTypeCreateStatus.InvalidResponse; }
                }
            }
            var customized = input.Id is not null && old[propertyId].IsNameCustomized;
            properties.Add(new(propertyId, customized ? old[propertyId].Name : metadata.Name, metadata.PropertyType, false, input.IsRequiredForCompletion.Value, metadata.InternalName, options, customized));
        }
        type.UpdateSpecialProperties(JsonSerializer.Serialize(properties));
        type.UpdateDefaults(JsonSerializer.Serialize(criterion is null ? Array.Empty<ActivityCriterion>() : [criterion], new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        type.UpdatePlaceholder(isPlaceholder);
        if (description is not null) type.UpdateDescription(description);
        var saved = await repository.UpdateConfigurationAsync(type, version, reservations, cancellationToken);
        return saved switch
        {
            ActivityTypeWriteResult.Saved => ActivityTypeCreateStatus.Created,
            ActivityTypeWriteResult.DuplicateRemoteProperty => ActivityTypeCreateStatus.DuplicateRemoteProperty,
            ActivityTypeWriteResult.DuplicateType => ActivityTypeCreateStatus.DuplicateType,
            _ => ActivityTypeCreateStatus.Conflict
        };
    }

    private static bool ValidCustomName(string? name) => name is null ||
        (!string.IsNullOrWhiteSpace(name) && name.Trim().ToUpperInvariant().Length <= ActivityType.MaxNormalizedNameLength);

    private static ActivityTypeCreateStatus MapLookupFailure(PropertyLookupStatus status) => status switch
    {
        PropertyLookupStatus.InvalidInput => ActivityTypeCreateStatus.InvalidInput,
        PropertyLookupStatus.NotFound => ActivityTypeCreateStatus.NotFound,
        PropertyLookupStatus.Unsupported => ActivityTypeCreateStatus.Unsupported,
        PropertyLookupStatus.Unavailable => ActivityTypeCreateStatus.Unavailable,
        _ => ActivityTypeCreateStatus.InvalidResponse
    };
}
