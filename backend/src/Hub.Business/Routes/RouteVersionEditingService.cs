namespace Hub.Business.Routes;

public sealed record RouteVersionEditActivity(Guid ActivityId, int Position, Guid? ElementId = null);
public sealed record RouteVersionEditRequirement(Guid TypeId, int Position, Guid? ElementId = null);
public sealed record RouteVersionEditInput(string? Version, string? Name,
    IReadOnlyList<RouteVersionEditActivity>? Activities, IReadOnlyList<RouteVersionEditRequirement>? Requirements);

/// <summary>Actualiza una versión solo si nunca tuvo asignaciones propias.</summary>
public interface IRouteVersionEditor
{
    Task<RouteWriteResult> EditAsync(Guid actorId, Guid versionId, RouteVersionEditInput input, CancellationToken cancellationToken);
}

/// <summary>Valida la solicitud antes de la comprobación transaccional de historial.</summary>
public sealed class RouteVersionEditingService(IRouteVersionEditor editor)
{
    public Task<RouteWriteResult> EditAsync(Guid actorId, Guid versionId, RouteVersionEditInput? input, CancellationToken token)
    {
        if (actorId == Guid.Empty || versionId == Guid.Empty || input is null ||
            string.IsNullOrWhiteSpace(input.Version) || input.Activities is null || input.Requirements is null)
            return Task.FromResult(new RouteWriteResult("invalid_input"));
        byte[] version;
        try { version = Convert.FromBase64String(input.Version); }
        catch (FormatException) { return Task.FromResult(new RouteWriteResult("invalid_input")); }
        var activities = input.Activities.Select(x => x is null ? null! : new RouteActivityInput(x.ActivityId, x.Position, x.ElementId)).ToArray();
        var requirements = input.Requirements.Select(x => x is null ? null! : new RouteRequirementInput(x.TypeId, x.Position, x.ElementId)).ToArray();
        if (version.Length != 8 || !RouteInputRules.IsValid(input.Name, activities, requirements, true))
            return Task.FromResult(new RouteWriteResult("invalid_input"));
        if (RouteInputRules.FindDuplicateActivityIds(activities.Select(x => x.ActivityId)).Length > 0)
            return Task.FromResult(new RouteWriteResult("repetition_not_allowed"));
        return editor.EditAsync(actorId, versionId, input, token);
    }
}
