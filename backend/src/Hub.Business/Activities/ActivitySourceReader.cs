using Hub.Business.ActivityTypes;

namespace Hub.Business.Activities;

/// <summary>Adapta la lectura de propiedades principales sin modificar HubSpot.</summary>
public sealed class ActivitySourceReader(IActivityTypePropertyReader reader) : IActivitySourceReader
{
    private readonly IActivityTypePropertyReader reader = reader ?? throw new ArgumentNullException(nameof(reader));

    /// <summary>Distingue una lista vacía válida, ausencia legítima de opciones y fallos de lectura.</summary>
    public async Task<ActivitySourceReadResult> ReadAsync(
        string internalName,
        string expectedPropertyType,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(internalName) || string.IsNullOrWhiteSpace(expectedPropertyType))
            return new(ActivitySourceReadStatus.InvalidInput, null);

        var result = await reader.FindAsync(internalName, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (result.Status != PropertyLookupStatus.Found)
        {
            var status = result.Status switch
            {
                PropertyLookupStatus.NotFound => ActivitySourceReadStatus.NotFound,
                PropertyLookupStatus.Unsupported => ActivitySourceReadStatus.Unsupported,
                PropertyLookupStatus.InvalidInput => ActivitySourceReadStatus.InvalidInput,
                PropertyLookupStatus.Unavailable => ActivitySourceReadStatus.Unavailable,
                _ => ActivitySourceReadStatus.InvalidResponse
            };
            return new(status, null);
        }

        var property = result.Property;
        if (property is null || !string.Equals(property.InternalName, internalName.Trim(), StringComparison.OrdinalIgnoreCase))
            return new(ActivitySourceReadStatus.InvalidResponse, null);
        if (!string.Equals(property.PropertyType, expectedPropertyType, StringComparison.Ordinal))
            return new(ActivitySourceReadStatus.TypeChanged, null);

        if (property.PropertyType is not ("select" or "multiSelect"))
        {
            return property.PropertyType is "text" or "textarea" or "phoneNumber"
                ? new(ActivitySourceReadStatus.NoOptions, null)
                : new(ActivitySourceReadStatus.Unsupported, null);
        }

        if (property.Options is null) return new(ActivitySourceReadStatus.InvalidResponse, null);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var options = new List<ActivitySourceOption>(property.Options.Count);
        foreach (var option in property.Options)
        {
            if (option is null || option.Value is null || option.Label is null || !seen.Add(option.Value))
                return new(ActivitySourceReadStatus.InvalidResponse, null);
            options.Add(new ActivitySourceOption(option.Value, option.Label, option.Hidden));
        }

        return new(ActivitySourceReadStatus.Available, options);
    }
}
