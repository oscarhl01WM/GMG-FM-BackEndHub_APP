using Hub.Business.Activities;
using Hub.Business.ActivityTypes;
using Hub.Business.RouteAssignments;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace Hub.Repositories.RouteAssignments;

internal sealed class RouteCatalogLockException(string code, string message) : InvalidOperationException(message)
{
    public string Code { get; } = code;
}

/// <summary>Protege tipos, versión y actividades en el orden compartido con copia y sincronización.</summary>
internal static class SqlRouteCatalogLocks
{
    internal sealed record Configuration(Guid TypeId, string CriterionSnapshot, string TemplateSnapshot);
    internal sealed record ProtectedCatalog(IReadOnlyDictionary<Guid, Configuration> Activities,
        IReadOnlyList<(Guid UnitId, Guid ActivityId)> Units);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static async Task<ProtectedCatalog> AcquireAsync(HubDbContext db, IRouteVersionLock versionLock, Guid versionId,
        string expectedRevision, IReadOnlyDictionary<Guid, string> catalogRevisions, CancellationToken token)
    {
        // Solo identifica recursos. Los valores sin confirmar nunca se usan para autorizar o guardar.
        var initialActivities = await db.RouteVersionActivities.FromSqlInterpolated($"""
            SELECT * FROM [ROUTE_VERSION_ACTIVITY] WITH (READUNCOMMITTED) WHERE [RouteVersionId] = {versionId}
            """).AsNoTracking().ToListAsync(token);
        var initialRequirements = await db.RouteVersionRequirements.FromSqlInterpolated($"""
            SELECT * FROM [ROUTE_VERSION_REQUIREMENT] WITH (READUNCOMMITTED) WHERE [RouteVersionId] = {versionId}
            """).AsNoTracking().ToListAsync(token);
        var activityIds = initialActivities.Select(x => x.ActivityId).Distinct().ToArray();
        var initialCatalog = await db.CatalogActivities.FromSqlRaw("SELECT * FROM [CATALOG_ACTIVITY] WITH (READUNCOMMITTED)")
            .AsNoTracking().Where(x => activityIds.Contains(x.Id)).Select(x => new { x.Id, x.TypeId }).ToListAsync(token);
        if (initialCatalog.Count != activityIds.Length) throw new RouteCatalogLockException("catalog_unavailable", "El catálogo no está disponible.");
        var typeIds = initialCatalog.Select(x => x.TypeId).Concat(initialRequirements.Select(x => x.ActivityTypeId))
            .Distinct().OrderBy(x => x).ToArray();
        var types = new Dictionary<Guid, (string InternalName, string PropertyType)>();
        foreach (var id in typeIds)
        {
            var type = await db.ActivityTypes.FromSqlInterpolated(
                $"SELECT * FROM [ACTIVITY_TYPE] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {id}")
                .AsNoTracking().SingleOrDefaultAsync(token);
            if (type is null) throw new RouteCatalogLockException("catalog_unavailable", "El tipo de actividad no está disponible.");
            types.Add(id, (type.InternalName, type.PropertyType));
        }
        var version = await versionLock.AcquireAsync(versionId, token);
        if (version is null || !version.IsActive || version.Revision != expectedRevision)
            throw new RouteCatalogLockException("route_changed", "La versión de ruta cambió o no está disponible.");
        var currentActivities = await db.RouteVersionActivities.AsNoTracking().Where(x => x.RouteVersionId == versionId).ToListAsync(token);
        var currentRequirements = await db.RouteVersionRequirements.AsNoTracking().Where(x => x.RouteVersionId == versionId).ToListAsync(token);
        if (!initialActivities.Select(x => (x.Id, x.ActivityId, x.Position)).ToHashSet()
                .SetEquals(currentActivities.Select(x => (x.Id, x.ActivityId, x.Position))) ||
            !initialRequirements.Select(x => (x.Id, x.ActivityTypeId, x.Position)).ToHashSet()
                .SetEquals(currentRequirements.Select(x => (x.Id, x.ActivityTypeId, x.Position))))
            throw new RouteCatalogLockException("route_changed", "La composición de la ruta cambió.");
        if (currentActivities.Count + currentRequirements.Count == 0)
            throw new RouteCatalogLockException("empty_route", "La versión está vacía.");
        if (currentActivities.Select(x => x.ActivityId).Distinct().Count() != currentActivities.Count)
            throw new RouteCatalogLockException("duplicate_route_activity", "La versión contiene actividades duplicadas.");
        if (!currentActivities.Select(x => x.ActivityId).ToHashSet().SetEquals(catalogRevisions.Keys))
            throw new RouteCatalogLockException("route_changed", "La composición de la ruta cambió.");
        var initialTypes = initialCatalog.ToDictionary(x => x.Id, x => x.TypeId);
        var protectedActivities = new Dictionary<Guid, Configuration>();
        foreach (var id in activityIds.OrderBy(x => x))
        {
            var activity = await db.CatalogActivities.FromSqlInterpolated(
                $"SELECT * FROM [CATALOG_ACTIVITY] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {id}")
                .AsNoTracking().SingleOrDefaultAsync(token);
            if (activity is null || activity.TypeId != initialTypes[id] || !activity.AvailableForSelection)
                throw new RouteCatalogLockException("route_activity_hidden", "La versión contiene actividades ocultas o inexistentes.");
            if (!catalogRevisions.TryGetValue(id, out var expected) || string.IsNullOrWhiteSpace(expected) ||
                !string.Equals(expected, Convert.ToBase64String(activity.Version), StringComparison.Ordinal))
                throw new RouteCatalogLockException("catalog_changed", "La configuración del catálogo cambió.");
            try
            {
                var criteria = ActivityTypeQueryService.ReadCriteria(activity.Criteria);
                var template = ActivityTemplateRules.Read(activity.ActivityTemplate);
                if (criteria.Count != 1 || !ActivityTemplateRules.IsValid(
                    template, criteria[0], activity.SpecialProperties))
                    throw new RouteCatalogLockException("activity_configuration_invalid", "La actividad no tiene configuración válida.");
                var type = types[activity.TypeId];
                var source = new ActivityPrincipalSource(type.InternalName, type.PropertyType, activity.SourceValue);
                protectedActivities.Add(id, new(activity.TypeId, JsonSerializer.Serialize(criteria, JsonOptions),
                    ActivityAssignmentSnapshotFactory.SerializeTemplate(template, source)));
            }
            catch (RouteCatalogLockException) { throw; }
            catch (Exception error) when (error is System.Text.Json.JsonException or ArgumentException or InvalidOperationException)
            { throw new RouteCatalogLockException("activity_configuration_invalid", "La actividad no tiene configuración válida."); }
        }
        return new ProtectedCatalog(protectedActivities,
            currentActivities.Select(x => (x.Id, x.ActivityId)).ToArray());
    }
}
