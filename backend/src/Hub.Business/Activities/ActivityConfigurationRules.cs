using Hub.Business.ActivityTypes;

namespace Hub.Business.Activities;

/// <summary>Valida la configuración local sin permitir alterar metadatos de HubSpot.</summary>
public static class ActivityConfigurationRules
{
    public static bool IsValid(string previousJson, string proposedJson)
    {
        try
        {
            var previous = ActivityTypeQueryService.ReadSpecialProperties(previousJson, true);
            var proposed = ActivityTypeQueryService.ReadSpecialProperties(proposedJson, true);
            var oldRemote = previous.Where(item => !item.IsLocal).ToDictionary(item => item.Id);
            var newRemote = proposed.Where(item => !item.IsLocal).ToDictionary(item => item.Id);
            if (oldRemote.Count != newRemote.Count) return false;
            foreach (var (id, item) in oldRemote)
            {
                if (!newRemote.TryGetValue(id, out var next) ||
                    item.Name != next.Name || item.PropertyType != next.PropertyType ||
                    item.InternalName != next.InternalName || !OptionsEqual(item.Options, next.Options))
                    return false;
            }
            var oldLocalIds = previous.Where(item => item.IsLocal).Select(item => item.Id).ToHashSet();
            foreach (var item in proposed.Where(item => item.IsLocal))
                if (item.InternalName is not null || (!oldLocalIds.Contains(item.Id) && item.PropertyType != "text")) return false;
            return true;
        }
        catch (InvalidOperationException) { return false; }
        catch (ArgumentException) { return false; }
    }

    private static bool OptionsEqual(IReadOnlyList<ActivityOptionView>? first, IReadOnlyList<ActivityOptionView>? second) =>
        first is null ? second is null : second is not null && first.SequenceEqual(second);
}
