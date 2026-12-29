namespace Hub.Business.Students;

/// <summary>Fechas operativas de un dato que participa en una respuesta autorizada.</summary>
public readonly record struct StudentCacheDatum(DateTimeOffset? FetchedAtUtc, DateTimeOffset? LastFailureAtUtc,
    string? FailureCategory = "unavailable");

public static class StudentCacheFreshness
{
    public static bool NeedsRefresh(DateTimeOffset? fetchedAtUtc, DateTimeOffset nowUtc, TimeSpan interval)
    {
        if (interval <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(interval));
        return fetchedAtUtc is null || fetchedAtUtc > nowUtc || nowUtc - fetchedAtUtc >= interval;
    }

    /// <summary>Solo considera componentes usados y con falla posterior al último éxito.</summary>
    public static DateTimeOffset? OldestAffected(IEnumerable<StudentCacheDatum> usedData, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(usedData);
        DateTimeOffset? oldest = null;
        foreach (var datum in usedData)
        {
            if (datum.FailureCategory is not ("unavailable" or "rate_limited") ||
                datum.FetchedAtUtc is not { } fetched || datum.LastFailureAtUtc is not { } failure ||
                fetched > nowUtc || failure > nowUtc || failure <= fetched || nowUtc - fetched <= TimeSpan.FromHours(24)) continue;
            if (oldest is null || fetched < oldest) oldest = fetched.ToUniversalTime();
        }
        return oldest;
    }
}
