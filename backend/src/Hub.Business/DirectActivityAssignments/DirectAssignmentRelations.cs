namespace Hub.Business.DirectActivityAssignments;

/// <summary>Clasifica únicamente una lectura coherente; los resultados de evaluación no intervienen.</summary>
public static class DirectAssignmentRelations
{
    public static string? Classify(bool active, bool hasCurrentRoute, bool hasCurrentLink)
    {
        if (hasCurrentLink && (!active || !hasCurrentRoute)) throw new InvalidOperationException("El vínculo vigente es incoherente.");
        return !active ? null : hasCurrentLink ? "route" : hasCurrentRoute ? "extra" : "without_route";
    }
}
