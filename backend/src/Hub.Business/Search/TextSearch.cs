using System.Globalization;
using System.Text;

namespace Hub.Business.Search;

/// <summary>Compara búsquedas de texto sin distinguir tildes o mayúsculas y conserva la letra ñ.</summary>
public static class TextSearch
{
    public static bool Contains(string? value, string? search) => string.IsNullOrWhiteSpace(search) ||
        (value is not null && Normalize(value).Contains(Normalize(search.Trim()), StringComparison.Ordinal));

    private static string Normalize(string value)
    {
        var decomposed = value.Normalize(NormalizationForm.FormD).ToLowerInvariant()
            .Replace("n\u0303", "ñ", StringComparison.Ordinal);
        var normalized = new StringBuilder(decomposed.Length);
        foreach (var character in decomposed)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(character);
            if (category is not (UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark))
                normalized.Append(character);
        }
        return normalized.ToString().Normalize(NormalizationForm.FormC);
    }
}
