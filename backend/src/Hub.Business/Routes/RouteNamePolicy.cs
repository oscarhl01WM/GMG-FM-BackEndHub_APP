using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Hub.Business.Routes;

/// <summary>Produce la clave de comparación sin cambiar el nombre visible.</summary>
public static class RouteNamePolicy
{
    public static string ComparisonKey(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var decomposed = name.Trim().Normalize(NormalizationForm.FormD);
        var result = new StringBuilder(decomposed.Length);
        foreach (var character in decomposed)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(character);
            if (category is not (UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark))
                result.Append(character);
        }
        var key = result.ToString().ToUpperInvariant().Normalize(NormalizationForm.FormC);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return key;
    }

    /// <summary>La huella limita el tamaño de los bloqueos; la igualdad comprueba la clave completa.</summary>
    public static byte[] Hash(string key) => SHA256.HashData(Encoding.Unicode.GetBytes(key));
}
