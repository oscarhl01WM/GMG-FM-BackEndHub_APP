namespace Hub.Business.Routes;

/// <summary>Valida una ruta nueva antes de su guardado transaccional.</summary>
public sealed class CreateRouteService(IRouteStore store)
{
    public async Task<RouteWriteResult> CreateAsync(Guid actorId, RouteWriteInput? input, CancellationToken cancellationToken)
    {
        if (actorId == Guid.Empty || input is null || !RouteInputRules.IsValid(input.Name, input.Activities, input.Requirements, false))
            return new("invalid_input");

        var activities = await store.GetActivitiesAsync(cancellationToken);
        var types = await store.GetTypesAsync(cancellationToken);
        var activityById = activities.ToDictionary(x => x.Id);
        var typeById = types.ToDictionary(x => x.Id);
        if (input.Activities!.Any(x => !activityById.ContainsKey(x.ActivityId))) return new("selection_unavailable");
        if (input.Requirements!.Any(x => !typeById.ContainsKey(x.TypeId))) return new("invalid_input");
        if (input.Requirements!.Any(x => !typeById[x.TypeId].IsPlaceholder)) return new("requirement_not_allowed");
        if (RouteInputRules.FindDuplicateActivityIds(input.Activities!.Select(x => x.ActivityId)).Length > 0)
            return new("repetition_not_allowed");
        // El repositorio vuelve a validar bajo bloqueo antes de confirmar.
        return await store.CreateAsync(actorId, input, cancellationToken);
    }
}

/// <summary>Comprobaciones comunes de entrada; no sustituyen la verificación transaccional.</summary>
public static class RouteInputRules
{
    /// <summary>Identifica actividades repetidas sin depender de la configuración de su tipo.</summary>
    public static Guid[] FindDuplicateActivityIds(IEnumerable<Guid> activityIds) =>
        activityIds.GroupBy(id => id).Where(group => group.Count() > 1).Select(group => group.Key).ToArray();

    public static bool IsValid(string? name, IReadOnlyList<RouteActivityInput>? activities,
        IReadOnlyList<RouteRequirementInput>? requirements, bool allowSourceElements)
    {
        if (string.IsNullOrWhiteSpace(name) || activities is null || requirements is null || activities.Count + requirements.Count == 0)
            return false;
        try { _ = RouteNamePolicy.ComparisonKey(name); }
        catch (ArgumentException) { return false; }
        if (activities.Any(x => x is null || x.ActivityId == Guid.Empty || x.Position < 1 ||
            x.SourceElementId == Guid.Empty || (!allowSourceElements && x.SourceElementId is not null))) return false;
        if (requirements.Any(x => x is null || x.TypeId == Guid.Empty || x.Position < 1 ||
            x.SourceElementId == Guid.Empty || (!allowSourceElements && x.SourceElementId is not null))) return false;
        return activities.Select(x => x.Position).Distinct().Count() == activities.Count &&
            requirements.Select(x => x.Position).Distinct().Count() == requirements.Count &&
            activities.Where(x => x.SourceElementId.HasValue).Select(x => x.SourceElementId).Distinct().Count() == activities.Count(x => x.SourceElementId.HasValue) &&
            requirements.Where(x => x.SourceElementId.HasValue).Select(x => x.SourceElementId).Distinct().Count() == requirements.Count(x => x.SourceElementId.HasValue);
    }
}
