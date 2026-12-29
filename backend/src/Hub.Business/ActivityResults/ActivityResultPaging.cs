namespace Hub.Business.ActivityResults;

public sealed record ActivityResultPageSlice<T>(IReadOnlyList<T> Items, int Offset, int Limit, bool HasMore);

/// <summary>Aplica los límites comunes al bloque ya ordenado y consultado con un elemento adicional.</summary>
public static class ActivityResultPaging
{
    public static bool IsValid(int offset, int limit) => offset >= 0 && limit is >= 1 and <= 100;

    public static ActivityResultPageSlice<T> Create<T>(IReadOnlyList<T> rows, int offset, int limit)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (!IsValid(offset, limit)) throw new ArgumentOutOfRangeException(nameof(limit), "La página no es válida.");
        return new(rows.Take(limit).ToArray(), offset, limit, rows.Count > limit);
    }
}