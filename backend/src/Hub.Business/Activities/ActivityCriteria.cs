namespace Hub.Business.Activities;

/// <summary>Configuración inicial de un criterio; su evaluación pertenece a una funcionalidad posterior.</summary>
public sealed record ActivityCriterion(string Kind, decimal? Minimum);

public static class ActivityCriteriaRules
{
    /// <summary>Una actividad configurada requiere exactamente un criterio válido.</summary>
    public static bool IsValidForActivity(ActivityCriterion? criterion) =>
        criterion is not null && IsValid([criterion]);

    /// <summary>Un módulo requiere un criterio que no dependa de otros módulos.</summary>
    public static bool IsValidForModule(ActivityCriterion? criterion) =>
        criterion is not null && criterion.Kind != "modules" && IsValid([criterion]);

    public static bool IsValid(IReadOnlyList<ActivityCriterion>? criteria)
    {
        if (criteria is null || criteria.Count > 1) return false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in criteria)
        {
            if (item is null || !seen.Add(item.Kind)) return false;
            if (item.Kind == "minimumGrade")
            {
                if (item.Minimum is null or < 0 or > 100 || decimal.Round(item.Minimum.Value, 2) != item.Minimum.Value) return false;
            }
            else if (item.Kind is not ("attendance" or "passFail" or "modules") || item.Minimum is not null)
                return false;
        }
        return true;
    }
}
