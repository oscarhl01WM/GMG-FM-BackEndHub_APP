using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Hub.Business.ActivityTypes;

namespace Hub.Api.ActivityResults;

public sealed record HubSpotWriteField(string InternalName, string PropertyType, JsonElement Value);
public enum HubSpotWriteStatus { Confirmed, AlreadyPresent, PermissionDenied, NotApplied, PropertyChanged, Unknown }
public sealed record HubSpotWriteResult(HubSpotWriteStatus Status, IReadOnlyCollection<string> ChangedProperties);
public interface IHubSpotResultWriter
{
    Task<HubSpotWriteResult> WriteAsync(string dealId, IReadOnlyList<HubSpotWriteField> fields, CancellationToken token);
}

/// <summary>Lee y actualiza un negocio identificado por el servidor sin reintentos de escritura.</summary>
public sealed class HubSpotResultWriter(HttpClient client, string? pipelineId, IActivityTypePropertyReader propertyReader) : IHubSpotResultWriter
{
    public async Task<HubSpotWriteResult> WriteAsync(string dealId, IReadOnlyList<HubSpotWriteField> fields, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dealId);
        ArgumentNullException.ThrowIfNull(fields);
        if (dealId is "." or ".." || string.IsNullOrWhiteSpace(pipelineId) || fields.Count == 0 || fields.Any(f => f is null || string.IsNullOrWhiteSpace(f.InternalName)) ||
            fields.Select(f => f.InternalName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != fields.Count)
            return Result(HubSpotWriteStatus.NotApplied);

        var selected = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var optionsToAdd = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var expectedOptions = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var patch = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var field in fields)
        {
            var value = field.Value;
            if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ||
                value.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(value.GetString())) continue;
            if (field.PropertyType == "multiSelect")
            {
                if (value.ValueKind != JsonValueKind.Array) return Result(HubSpotWriteStatus.NotApplied);
                var options = new List<string>();
                foreach (var item in value.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(item.GetString()) || item.GetString()!.Contains(';'))
                        return Result(HubSpotWriteStatus.NotApplied);
                    options.Add(item.GetString()!);
                }
                if (options.Distinct(StringComparer.Ordinal).Count() != options.Count) return Result(HubSpotWriteStatus.NotApplied);
                if (options.Count > 0) selected.Add(field.InternalName, options.ToArray());
            }
            else if (field.PropertyType is "text" or "textarea" or "phoneNumber" or "select" && value.ValueKind == JsonValueKind.String)
                patch.Add(field.InternalName, value.Clone());
            else if (field.PropertyType == "number" && value.ValueKind == JsonValueKind.Number)
                patch.Add(field.InternalName, value.GetRawText());
            else return Result(HubSpotWriteStatus.NotApplied);
        }
        if (selected.Count == 0 && patch.Count == 0) return Result(HubSpotWriteStatus.NotApplied);

        var path = $"/crm/v3/objects/deals/{Uri.EscapeDataString(dealId)}";
        var propertiesToRead = selected.Keys.Concat(["estado", "pipeline"]).Distinct(StringComparer.Ordinal).ToArray();
        var query = "?properties=" + Uri.EscapeDataString(string.Join(',', propertiesToRead));
        try
        {
            using var response = await client.GetAsync(path + query, token);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) return Result(HubSpotWriteStatus.PermissionDenied);
            if (!response.IsSuccessStatusCode) return Result(HubSpotWriteStatus.NotApplied);
            await using var stream = await response.Content.ReadAsStreamAsync(token);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: token);
            var root = document.RootElement;
            if (!MatchesDeal(root, dealId) || !root.TryGetProperty("archived", out var archived) || archived.ValueKind != JsonValueKind.False ||
                !root.TryGetProperty("properties", out var properties) || properties.ValueKind != JsonValueKind.Object ||
                !properties.TryGetProperty("estado", out var status) || status.ValueKind != JsonValueKind.String || status.GetString() != "Activo" ||
                !properties.TryGetProperty("pipeline", out var pipeline) || pipeline.ValueKind != JsonValueKind.String || pipeline.GetString() != pipelineId)
                return Result(HubSpotWriteStatus.NotApplied);
            foreach (var (name, wanted) in selected)
            {
                if (!properties.TryGetProperty(name, out var remote)) return Result(HubSpotWriteStatus.PropertyChanged);
                if (remote.ValueKind is not (JsonValueKind.String or JsonValueKind.Null)) return Result(HubSpotWriteStatus.NotApplied);
                var existing = (remote.ValueKind == JsonValueKind.Null ? "" : remote.GetString() ?? "")
                    .Split(';', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
                var missing = wanted.Where(option => !existing.Contains(option)).ToArray();
                if (missing.Length > 0)
                {
                    optionsToAdd.Add(name, missing);
                    existing.UnionWith(wanted);
                    expectedOptions.Add(name, existing);
                    patch.Add(name, ";" + string.Join(';', missing));
                }
            }
        }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException or JsonException)
        { return Result(HubSpotWriteStatus.NotApplied); }
        try
        {
            foreach (var field in fields.Where(field => patch.ContainsKey(field.InternalName) || selected.ContainsKey(field.InternalName)))
            {
                var metadata = await propertyReader.FindAsync(field.InternalName, token);
                if (metadata.Status is PropertyLookupStatus.NotFound or PropertyLookupStatus.Unsupported or PropertyLookupStatus.InvalidInput)
                    return Result(HubSpotWriteStatus.PropertyChanged);
                if (metadata.Status != PropertyLookupStatus.Found || metadata.Property is null)
                    return Result(HubSpotWriteStatus.NotApplied);
                if (!string.Equals(metadata.Property.InternalName, field.InternalName, StringComparison.OrdinalIgnoreCase) ||
                    metadata.Property.PropertyType != field.PropertyType ||
                    !OptionsExist(field, metadata.Property, optionsToAdd.GetValueOrDefault(field.InternalName) ?? []))
                    return Result(HubSpotWriteStatus.PropertyChanged);
            }
        }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException or JsonException)
        { return Result(HubSpotWriteStatus.NotApplied); }
        if (patch.Count == 0) return Result(HubSpotWriteStatus.AlreadyPresent);

        try
        {
            using var response = await client.PatchAsJsonAsync(path, new { properties = patch }, token);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) return Result(HubSpotWriteStatus.PermissionDenied);
            if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity) return Result(HubSpotWriteStatus.PropertyChanged);
            if (!response.IsSuccessStatusCode) return Result(HubSpotWriteStatus.Unknown);
            await using var stream = await response.Content.ReadAsStreamAsync(token);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: token);
            return MatchesWrittenProperties(document.RootElement, dealId, fields, patch.Keys, expectedOptions)
                ? new(HubSpotWriteStatus.Confirmed, patch.Keys.ToArray()) : Result(HubSpotWriteStatus.Unknown);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException or JsonException)
        { return Result(HubSpotWriteStatus.Unknown); }
    }

    private static bool MatchesDeal(JsonElement root, string id) => root.ValueKind == JsonValueKind.Object &&
        root.TryGetProperty("id", out var found) && found.ValueKind == JsonValueKind.String && found.GetString() == id;

    private static bool OptionsExist(HubSpotWriteField field, HubSpotPropertyMetadata metadata, IReadOnlyList<string> optionsToAdd)
    {
        if (field.PropertyType is not ("select" or "multiSelect")) return true;
        if (metadata.Options is null) return false;
        var available = metadata.Options.Where(option => !option.Hidden).Select(option => option.Value).ToHashSet(StringComparer.Ordinal);
        return field.PropertyType == "select"
            ? field.Value.ValueKind == JsonValueKind.String && available.Contains(field.Value.GetString()!)
            : field.Value.ValueKind == JsonValueKind.Array && optionsToAdd.All(available.Contains);
    }

    private static bool MatchesWrittenProperties(JsonElement root, string dealId, IReadOnlyList<HubSpotWriteField> fields,
        IEnumerable<string> changed, IReadOnlyDictionary<string, HashSet<string>> expectedOptions)
    {
        if (!MatchesDeal(root, dealId) || !root.TryGetProperty("archived", out var archived) || archived.ValueKind != JsonValueKind.False ||
            !root.TryGetProperty("properties", out var properties) || properties.ValueKind != JsonValueKind.Object) return false;
        foreach (var name in changed)
        {
            if (!properties.TryGetProperty(name, out var returned) || returned.ValueKind != JsonValueKind.String) return false;
            var field = fields.Single(item => item.InternalName == name);
            var text = returned.GetString();
            if (text is null) return false;
            if (field.PropertyType == "multiSelect")
            {
                if (!expectedOptions.TryGetValue(name, out var expected) ||
                    !expected.IsSubsetOf(text.Split(';', StringSplitOptions.RemoveEmptyEntries))) return false;
            }
            else if (field.PropertyType == "number")
            {
                try
                {
                    using var number = JsonDocument.Parse(text);
                    if (number.RootElement.ValueKind != JsonValueKind.Number || !JsonElement.DeepEquals(field.Value, number.RootElement)) return false;
                }
                catch (JsonException) { return false; }
            }
            else if (text != field.Value.GetString()) return false;
        }
        return true;
    }
    private static HubSpotWriteResult Result(HubSpotWriteStatus status) => new(status, []);
}
