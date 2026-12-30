using Hub.Models.ActivityResults;

namespace Hub.Business.ActivityResults;

/// <summary>Reglas de exclusión; la adquisición debe ser atómica en la persistencia.</summary>
public static class SendBarrierPolicy
{
    public static bool IsActive(SendState state) => state switch
    {
        SendState.Confirmed or SendState.AlreadyPresent or SendState.FailedNotApplied or SendState.Cancelled => false,
        _ => true
    };

    /// <remarks>Las claves deben proceder de identidades canónicas verificadas en el servidor.</remarks>
    public static bool Conflicts(Guid firstAssignment, IEnumerable<string> firstResources,
        Guid secondAssignment, IEnumerable<string> secondResources)
    {
        if (firstAssignment == Guid.Empty || secondAssignment == Guid.Empty)
            throw new ArgumentException("Las asignaciones son obligatorias.");
        ArgumentNullException.ThrowIfNull(firstResources);
        ArgumentNullException.ThrowIfNull(secondResources);
        var first = firstResources.ToArray();
        var second = secondResources.ToArray();
        if (first.Length == 0 || second.Length == 0 || first.Any(string.IsNullOrWhiteSpace) || second.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("Las claves de recursos son obligatorias.");
        return firstAssignment == secondAssignment || first.Intersect(second, StringComparer.Ordinal).Any();
    }
}
