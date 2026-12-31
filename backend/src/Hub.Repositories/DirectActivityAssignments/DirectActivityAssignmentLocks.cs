using Hub.Business.DirectActivityAssignments;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hub.Repositories.DirectActivityAssignments;

/// <summary>Protege tipos → versión opcional → catálogo antes de bloquear el negocio; no convierte lecturas de catálogo en escrituras.</summary>
public sealed class DirectActivityAssignmentLocks(HubDbContext db)
{
    internal async Task<IReadOnlyList<DirectCatalogActivity>> AcquireAsync(DirectPreliminary preliminary,
        IReadOnlyList<DirectActivitySelection> selected, CancellationToken token)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("Se requiere una transacción SQL.");
        var types = new Dictionary<Guid, Hub.Models.ActivityTypes.ActivityType>();
        foreach (var id in preliminary.ActivityTypes.Values.Distinct().OrderBy(x => x))
        {
            var type = await db.ActivityTypes.FromSqlInterpolated($"SELECT * FROM [ACTIVITY_TYPE] WITH (HOLDLOCK) WHERE [Id] = {id}")
                .AsNoTracking().SingleOrDefaultAsync(token);
            if (type is null) throw new DirectAssignmentException("catalog_changed", DirectFailureScope.Catalog);
            types.Add(id, type);
        }
        if (preliminary.RouteVersionId is Guid versionId)
        {
            var version = await db.RouteVersions.FromSqlInterpolated($"SELECT * FROM [ROUTE_VERSION] WITH (HOLDLOCK) WHERE [Id] = {versionId}")
                .AsNoTracking().SingleOrDefaultAsync(token);
            if (version is null) throw new DirectAssignmentException("business_changed");
        }
        var values = new Dictionary<Guid, DirectCatalogActivity>();
        foreach (var id in selected.Select(x => x.ActivityId).OrderBy(x => x))
        {
            var activity = await db.CatalogActivities.FromSqlInterpolated($"SELECT * FROM [CATALOG_ACTIVITY] WITH (HOLDLOCK) WHERE [Id] = {id}")
                .AsNoTracking().SingleOrDefaultAsync(token);
            if (activity is null || !activity.AvailableForSelection) throw new DirectAssignmentException("activity_hidden", DirectFailureScope.Catalog);
            if (activity.TypeId != preliminary.ActivityTypes[id]) throw new DirectAssignmentException("catalog_changed", DirectFailureScope.Catalog);
            var capture = DirectActivityAssignmentCatalogQuery.Capture(activity, types[activity.TypeId]);
            if (capture.CatalogVersion != selected.Single(x => x.ActivityId == id).ExpectedCatalogVersion)
                throw new DirectAssignmentException("catalog_changed", DirectFailureScope.Catalog);
            values.Add(id, capture);
        }
        return selected.Select(x => values[x.ActivityId]).ToArray();
    }
}
