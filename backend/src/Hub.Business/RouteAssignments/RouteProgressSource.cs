namespace Hub.Business.RouteAssignments;

/// <summary>Unidad concreta o espacio reservado de una versión de ruta.</summary>
public sealed record RouteProgressUnitDefinition(Guid Id, Guid? ActivityId, Guid? TypeId);
/// <summary>Vínculo vigente con su asignación y evaluación local.</summary>
public sealed record RouteProgressLink(Guid UnitId, Guid AssignmentId, Guid ActivityId, Guid TypeId,
    bool Active, RouteUnitResult? Result);

/// <summary>Consulta indicadores únicamente para identidades de negocio autorizadas.</summary>
public interface IRouteProgressSource
{
    Task<IReadOnlyDictionary<Guid, RouteProgressSummary>> ReadAsync(Guid actorId,
        IReadOnlyCollection<Guid> studentIds, CancellationToken cancellationToken);
}

/// <summary>Lee avance dentro de una captura serializable previamente establecida.</summary>
public interface IRouteProgressSnapshotSource
{
    Task<IReadOnlyDictionary<Guid, RouteProgressSummary>> ReadForSnapshotAsync(Guid actorId,
        IReadOnlyCollection<Guid> studentIds, CancellationToken cancellationToken);
}

/// <summary>Comprueba la correspondencia entre unidades y asignaciones antes de calcular.</summary>
public static class RouteProgressAssembler
{
    /// <summary>Los vínculos inconsistentes no se interpretan como unidades aprobadas o pendientes.</summary>
    public static RouteProgressInput Build(IReadOnlyList<RouteProgressUnitDefinition> units,
        IReadOnlyList<RouteProgressLink> links)
    {
        ArgumentNullException.ThrowIfNull(units);
        ArgumentNullException.ThrowIfNull(links);
        if (units.Any(unit => unit is null || unit.Id == Guid.Empty ||
                (unit.ActivityId.HasValue == unit.TypeId.HasValue) || unit.ActivityId == Guid.Empty || unit.TypeId == Guid.Empty) ||
            units.Select(unit => unit.Id).Distinct().Count() != units.Count ||
            links.Any(link => link is null || link.UnitId == Guid.Empty || link.AssignmentId == Guid.Empty ||
                link.ActivityId == Guid.Empty || link.TypeId == Guid.Empty || !link.Active || link.Result is null) ||
            links.Select(link => link.UnitId).Distinct().Count() != links.Count ||
            links.Select(link => link.AssignmentId).Distinct().Count() != links.Count)
            return new("unavailable", []);

        var definitions = units.ToDictionary(unit => unit.Id);
        foreach (var link in links)
        {
            if (!definitions.TryGetValue(link.UnitId, out var unit) ||
                (unit.ActivityId.HasValue && unit.ActivityId != link.ActivityId) ||
                (unit.TypeId.HasValue && unit.TypeId != link.TypeId)) return new("unavailable", []);
        }
        var evaluations = links.ToDictionary(link => link.UnitId, link => link.Result);
        return new("available", units.Select(unit => evaluations.GetValueOrDefault(unit.Id)).ToArray());
    }
}
