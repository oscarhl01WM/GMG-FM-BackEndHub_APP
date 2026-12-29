using System.Collections.Frozen;

namespace Hub.Business.RouteAssignments;

public sealed record RouteSelectionFilter(string? Search, string? Specialty, string? Coordination);
public enum RouteSelectionChange { AddFiltered, RemoveFiltered, Select, Deselect }

/// <summary>Selección fijada por actor, con inclusiones manuales y exclusiones explícitas.</summary>
public sealed class RouteSelectionSnapshot
{
    public RouteSelectionSnapshot(Guid id, Guid actorId, Guid revision, IEnumerable<Guid> manual,
        IEnumerable<Guid> filtered, IEnumerable<Guid> excluded)
    {
        if (id == Guid.Empty || actorId == Guid.Empty || revision == Guid.Empty ||
            manual is null || filtered is null || excluded is null) throw new ArgumentException("La selección requiere identidad y conjuntos válidos.");
        Id = id; ActorId = actorId; Revision = revision;
        ManualIds = manual.ToFrozenSet(); FilteredIds = filtered.ToFrozenSet(); ExcludedIds = excluded.ToFrozenSet();
        if (ManualIds.Contains(Guid.Empty) || FilteredIds.Contains(Guid.Empty) || ExcludedIds.Contains(Guid.Empty) ||
            ManualIds.Overlaps(ExcludedIds)) throw new ArgumentException("La selección contiene identidades o exclusiones inválidas.");
        SelectedIds = ManualIds.Concat(FilteredIds).Where(x => !ExcludedIds.Contains(x)).ToFrozenSet();
    }
    public Guid Id { get; }
    public Guid ActorId { get; }
    public Guid Revision { get; }
    public IReadOnlySet<Guid> ManualIds { get; }
    public IReadOnlySet<Guid> FilteredIds { get; }
    public IReadOnlySet<Guid> ExcludedIds { get; }
    public IReadOnlySet<Guid> SelectedIds { get; }
}

public sealed class RouteSelectionException(string code) : Exception(code)
{
    public string Code { get; } = code;
}

/// <summary>La fuente consulta el pipeline vigente, negocios activos y el alcance de lectura del actor.</summary>
public interface IRouteSelectionSource
{
    /// <summary>Resuelve todos los resultados de búsqueda y filtros combinados, no solo la página visible.</summary>
    Task<IReadOnlyList<Guid>> FindAllFilteredAsync(Guid actorId, RouteSelectionFilter filter, CancellationToken cancellationToken);
    Task<IReadOnlyList<Guid>> FindEligibleAsync(Guid actorId, IReadOnlyCollection<Guid> studentIds, CancellationToken cancellationToken);
}

/// <summary>El guardado debe comparar actor y revisión de forma atómica.</summary>
public interface IRouteSelectionStore
{
    Task<RouteSelectionSnapshot?> FindForActorAsync(Guid actorId, Guid selectionId, CancellationToken cancellationToken);
    Task<bool> CreateAsync(RouteSelectionSnapshot value, CancellationToken cancellationToken);
    Task<bool> ReplaceAsync(RouteSelectionSnapshot value, Guid expectedRevision, CancellationToken cancellationToken);
}

/// <summary>Prepara selecciones de negocios sin consultar ni modificar negocios anteriores.</summary>
/// <remarks>El proveedor real y la persistencia no se registran hasta resolver las integraciones y permisos.</remarks>
public sealed class RouteAssignmentSelectionService(IRouteSelectionSource source, IRouteSelectionStore store)
{
    public async Task<RouteSelectionSnapshot> CreateAsync(Guid actorId, IReadOnlyCollection<Guid> manualIds, CancellationToken token)
    {
        try { return await CreateCoreAsync(actorId, manualIds, token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (RouteSelectionException) { throw; }
        catch (Exception) { throw new RouteSelectionException("selection_source_unavailable"); }
    }

    private async Task<RouteSelectionSnapshot> CreateCoreAsync(Guid actorId, IReadOnlyCollection<Guid> manualIds, CancellationToken token)
    {
        var ids = ValidateIds(actorId, manualIds);
        if (ids.Count > 0) await RequireEligibleAsync(actorId, ids, token);
        var snapshot = new RouteSelectionSnapshot(Guid.NewGuid(), actorId, Guid.NewGuid(), ids, [], []);
        if (!await store.CreateAsync(snapshot, token)) throw new RouteSelectionException("selection_changed");
        return snapshot;
    }

    public async Task<RouteSelectionSnapshot> UpdateAsync(Guid actorId, Guid selectionId, Guid expectedRevision,
        RouteSelectionChange change, IReadOnlyCollection<Guid> ids, RouteSelectionFilter? filter, CancellationToken token)
    {
        try { return await UpdateCoreAsync(actorId, selectionId, expectedRevision, change, ids, filter, token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (RouteSelectionException) { throw; }
        catch (Exception) { throw new RouteSelectionException("selection_source_unavailable"); }
    }

    private async Task<RouteSelectionSnapshot> UpdateCoreAsync(Guid actorId, Guid selectionId, Guid expectedRevision,
        RouteSelectionChange change, IReadOnlyCollection<Guid> ids, RouteSelectionFilter? filter, CancellationToken token)
    {
        var chosen = ValidateIds(actorId, ids);
        if (selectionId == Guid.Empty || expectedRevision == Guid.Empty || !Enum.IsDefined(change))
            throw new RouteSelectionException("invalid_input");
        var current = await store.FindForActorAsync(actorId, selectionId, token);
        if (current is null || current.ActorId != actorId || current.Id != selectionId) throw new RouteSelectionException("selection_unavailable");
        if (current.Revision != expectedRevision) throw new RouteSelectionException("selection_changed");
        var manual = current.ManualIds.ToHashSet();
        var filtered = current.FilteredIds.ToHashSet();
        var excluded = current.ExcludedIds.ToHashSet();

        if (change is RouteSelectionChange.AddFiltered or RouteSelectionChange.RemoveFiltered)
        {
            if (filter is null || chosen.Count != 0)
                throw new RouteSelectionException("invalid_input");
            var matches = await source.FindAllFilteredAsync(actorId, filter, token);
            var resolved = ValidateSource(matches);
            if (change == RouteSelectionChange.AddFiltered) { filtered.UnionWith(resolved); excluded.ExceptWith(resolved); }
            else filtered.ExceptWith(resolved);
        }
        else
        {
            if (filter is not null || chosen.Count == 0) throw new RouteSelectionException("invalid_input");
            if (change == RouteSelectionChange.Select)
            {
                await RequireEligibleAsync(actorId, chosen, token);
                manual.UnionWith(chosen); excluded.ExceptWith(chosen);
            }
            else { manual.ExceptWith(chosen); excluded.UnionWith(chosen); }
        }
        var updated = new RouteSelectionSnapshot(selectionId, actorId, Guid.NewGuid(), manual, filtered, excluded);
        if (!await store.ReplaceAsync(updated, expectedRevision, token)) throw new RouteSelectionException("selection_changed");
        return updated;
    }

    private async Task RequireEligibleAsync(Guid actorId, IReadOnlyCollection<Guid> ids, CancellationToken token)
    {
        var eligible = ValidateSource(await source.FindEligibleAsync(actorId, ids, token));
        if (!eligible.SetEquals(ids)) throw new RouteSelectionException("selection_ineligible");
    }

    private static HashSet<Guid> ValidateIds(Guid actorId, IReadOnlyCollection<Guid> ids)
    {
        if (actorId == Guid.Empty || ids is null || ids.Contains(Guid.Empty)) throw new RouteSelectionException("invalid_input");
        return ids.ToHashSet();
    }

    private static HashSet<Guid> ValidateSource(IReadOnlyList<Guid> ids)
    {
        if (ids is null || ids.Contains(Guid.Empty) || ids.Distinct().Count() != ids.Count)
            throw new RouteSelectionException("selection_source_unavailable");
        return ids.ToHashSet();
    }
}
