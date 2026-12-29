using System.Text.Json;
using Hub.Business.RouteAssignments;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hub.Repositories.RouteAssignments;

/// <summary>Guarda la selección por actor y compara su revisión de forma atómica.</summary>
public sealed class RouteAssignmentSelectionRepository(HubDbContext db) : IRouteSelectionStore
{
    public async Task<RouteSelectionSnapshot?> FindForActorAsync(Guid actorId, Guid selectionId, CancellationToken token)
    {
        var row = await db.RouteSelections.AsNoTracking().SingleOrDefaultAsync(x => x.Id == selectionId && x.ActorId == actorId, token);
        if (row is null) return null;
        try
        {
            return new(row.Id, row.ActorId, row.Revision, Read(row.ManualJson), Read(row.FilteredJson), Read(row.ExcludedJson));
        }
        catch (Exception error) when (error is JsonException or ArgumentException)
        { throw new InvalidOperationException("La selección guardada no está disponible.", error); }
    }

    public async Task<bool> CreateAsync(RouteSelectionSnapshot value, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (db.ChangeTracker.HasChanges()) throw new InvalidOperationException("El contexto contiene cambios pendientes.");
        db.RouteSelections.Add(new RouteSelectionRow { Id = value.Id, ActorId = value.ActorId, Revision = value.Revision,
            ManualJson = Write(value.ManualIds), FilteredJson = Write(value.FilteredIds), ExcludedJson = Write(value.ExcludedIds) });
        await db.SaveChangesAsync(token);
        return true;
    }

    public async Task<bool> ReplaceAsync(RouteSelectionSnapshot value, Guid expectedRevision, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (expectedRevision == Guid.Empty || db.ChangeTracker.HasChanges()) return false;
        var manual = Write(value.ManualIds); var filtered = Write(value.FilteredIds); var excluded = Write(value.ExcludedIds);
        return await db.RouteSelections.Where(x => x.Id == value.Id && x.ActorId == value.ActorId && x.Revision == expectedRevision)
            .ExecuteUpdateAsync(x => x.SetProperty(r => r.Revision, value.Revision)
                .SetProperty(r => r.ManualJson, manual).SetProperty(r => r.FilteredJson, filtered)
                .SetProperty(r => r.ExcludedJson, excluded), token) == 1;
    }

    private static Guid[] Read(string json) => JsonSerializer.Deserialize<Guid[]>(json) ?? throw new JsonException();
    private static string Write(IEnumerable<Guid> ids) => JsonSerializer.Serialize(ids.OrderBy(x => x).ToArray());
}
