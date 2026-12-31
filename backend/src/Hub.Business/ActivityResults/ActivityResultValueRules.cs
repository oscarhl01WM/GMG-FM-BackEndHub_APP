using System.Text.Json;
using System.Text.RegularExpressions;
using Hub.Business.ActivityTypes;

namespace Hub.Business.ActivityResults;

/// <summary>Validaciones de valores registradas para seguimiento individual.</summary>
public static class ActivityResultValueRules
{
    /// <summary>Comprueba presencia sin modificar el valor capturado.</summary>
    public static bool IsPresent(JsonElement? value) => value is { } item && item.ValueKind switch
    {
        JsonValueKind.String => !string.IsNullOrWhiteSpace(item.GetString()),
        JsonValueKind.Array => item.GetArrayLength() > 0,
        JsonValueKind.True or JsonValueKind.False or JsonValueKind.Number => true,
        _ => false
    };

    /// <summary>Valida la escala y la precisión de una calificación obtenida.</summary>
    public static bool IsValidGrade(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetDecimal(out var grade) || grade is < 0 or > 100)
            return false;
        return ((decimal.GetBits(grade)[3] >> 16) & 0xff) <= 2;
    }

    /// <summary>Valida el tipo y conserva únicamente selecciones ocultas que ya existían.</summary>
    public static bool IsValidFieldValue(string propertyType, IReadOnlyList<ActivityOptionView>? options,
        JsonElement? value, JsonElement? previous)
    {
        if (propertyType is not ("text" or "textarea" or "phoneNumber" or "number" or "select" or "multiSelect")) return false;
        if (value is null || value.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return true;
        var item = value.Value;
        if (propertyType == "number") return IsRoundTripNumber(item);
        if (propertyType == "phoneNumber") return item.ValueKind == JsonValueKind.String && IsValidPhone(item.GetString());
        if (propertyType is "text" or "textarea") return item.ValueKind == JsonValueKind.String;
        if (options is null || options.Any(option => option is null) ||
            options.Select(option => option.Value).Distinct(StringComparer.Ordinal).Count() != options.Count) return false;
        var selected = new List<string>();
        if (propertyType == "select")
        {
            if (item.ValueKind != JsonValueKind.String || item.GetString() is not { } single) return false;
            selected.Add(single);
        }
        else
        {
            if (item.ValueKind != JsonValueKind.Array) return false;
            foreach (var entry in item.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.String || entry.GetString() is not { } option) return false;
                selected.Add(option);
            }
        }
        if (selected.Distinct(StringComparer.Ordinal).Count() != selected.Count) return false;
        var previousValues = new HashSet<string>(StringComparer.Ordinal);
        if (previous is { ValueKind: JsonValueKind.String } previousSingle && previousSingle.GetString() is { } oldValue)
            previousValues.Add(oldValue);
        else if (previous is { ValueKind: JsonValueKind.Array } previousArray)
            foreach (var old in previousArray.EnumerateArray())
                if (old.ValueKind == JsonValueKind.String && old.GetString() is { } oldOption) previousValues.Add(oldOption);
        foreach (var selectedValue in selected)
        {
            var option = options.FirstOrDefault(entry => entry.Value == selectedValue);
            if (option is null || (option.Hidden && !previousValues.Contains(selectedValue))) return false;
        }
        return true;
    }

    /// <summary>Valida el formato canónico de Costa Rica sin comprobar la asignación del número.</summary>
    public static bool IsValidPhone(string? value) => string.IsNullOrWhiteSpace(value) ||
        Regex.IsMatch(value, @"\A\+506[0-9]{8}(?: ext [0-9]{1,6})?\z", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    private static bool IsRoundTripNumber(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out var number) || !double.IsFinite(number)) return false;
        return JsonElement.DeepEquals(value, JsonSerializer.SerializeToElement(number));
    }
}
