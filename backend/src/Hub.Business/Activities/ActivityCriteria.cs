namespace Hub.Business.Activities;

/// <summary>Configuración inicial de un criterio; su evaluación pertenece a una funcionalidad posterior.</summary>
public sealed record ActivityCriterion(string Kind, decimal? Minimum);

public static class ActivityCriteriaRules
{
    public static bool IsValid(IReadOnlyList<ActivityCriterion>? criteria)
    {
        if (criteria is null) return false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in criteria)
        {
            if (item is null || !seen.Add(item.Kind)) return false;
            if (item.Kind == "minimumGrade")
            {
                if (item.Minimum is null or < 0 or > 100) return false;
            }
            else if (item.Kind is not ("attendance" or "passFail" or "modules") || item.Minimum is not null)
                return false;
        }
        return true;
    }
}
