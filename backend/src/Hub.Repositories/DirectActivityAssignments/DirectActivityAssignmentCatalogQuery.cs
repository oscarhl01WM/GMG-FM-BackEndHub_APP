using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hub.Business.Activities;
using Hub.Business.ActivityTypes;
using Hub.Business.DirectActivityAssignments;
using Hub.Business.Search;
using Hub.Models.Activities;
using Hub.Models.ActivityTypes;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hub.Repositories.DirectActivityAssignments;

/// <summary>Catálogo operativo independiente del administrativo; una falla de lectura nunca se convierte en vacío.</summary>
public sealed class DirectActivityAssignmentCatalogQuery(HubDbContext db) : IDirectActivityAssignmentCatalog
{
    public async Task<DirectCatalogSnapshot> ReadAsync(CancellationToken token)
    {
        if (db.Database.CurrentTransaction is not null || db.ChangeTracker.HasChanges())
            throw new InvalidOperationException("La lectura requiere un contexto limpio.");
        await using var transaction = db.Database.IsSqlServer() ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token) : null;
        // Lecturas S retenidas: compatibles con los lectores de catálogo de SEG-04.
        var types = await db.ActivityTypes.AsNoTracking().ToDictionaryAsync(x => x.Id, token);
        var rows = await db.CatalogActivities.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync(token);
        var items = new List<DirectCatalogActivity>();
        foreach (var row in rows.Where(x => x.AvailableForSelection))
        {
            if (!types.TryGetValue(row.TypeId, out var type)) throw new DirectAssignmentException("source_unavailable", DirectFailureScope.Shared);
            try { items.Add(Capture(row, type)); }
            catch (DirectAssignmentException error) when (error.Code == "activity_configuration_invalid") { /* No ofrecer configuración inválida. */ }
        }
        if (transaction is not null) await transaction.CommitAsync(token);
        var labelled = Label(items);
        return new(labelled, Hash(labelled.OrderBy(x => x.Detail.Id).Select(x => new { x.Detail.Id, x.CatalogVersion })));
    }

    public async Task<DirectCatalogPage> FindPageAsync(string? search, int page, string? expectedCatalogRevision, CancellationToken token)
    {
        if (page < 1) throw new DirectAssignmentException("invalid_input");
        var snapshot = await ReadAsync(token);
        if (expectedCatalogRevision is not null && snapshot.Revision != expectedCatalogRevision)
            throw new DirectAssignmentException("catalog_set_changed", DirectFailureScope.Catalog);
        var values = snapshot.Activities.Where(x => TextSearch.Contains(x.Detail.Name, search) || TextSearch.Contains(x.Detail.TypeName, search))
            .OrderBy(x => x.Detail.Name, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Detail.TypeName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Detail.Id).ToArray();
        var offset = ((long)page - 1) * 20;
        return new(offset >= values.Length ? [] : values.Skip((int)offset).Take(20)
            .Select(x => new DirectCatalogItem(x.Detail.Id, x.Detail.Name, x.Detail.TypeId, x.Detail.TypeName, x.PresentationLabel)).ToArray(),
            page, 20, values.Length, snapshot.Revision);
    }

    internal static DirectCatalogActivity Capture(CatalogActivity activity, ActivityType type)
    {
        if (!activity.AvailableForSelection) throw new DirectAssignmentException("activity_hidden", DirectFailureScope.Catalog);
        try
        {
            var criteria = ActivityTypeQueryService.ReadCriteria(activity.Criteria);
            var template = ActivityTemplateRules.Read(activity.ActivityTemplate);
            if (criteria.Count != 1 || !ActivityTemplateRules.IsValid(template, criteria[0], activity.SpecialProperties))
                throw new DirectAssignmentException("activity_configuration_invalid", DirectFailureScope.Catalog);
            var detail = new ActivityDetail(activity.Id, activity.TypeId, type.Name, activity.Name, true,
                ActivityTypeQueryService.ReadSpecialProperties(activity.SpecialProperties, true), criteria,
                Convert.ToBase64String(activity.Version), activity.CreatedBy, activity.CreatedAt, activity.LastEditedBy, activity.LastEditedAt)
            { ActivityTemplate = template, ConfigurationStatus = "ready", PrincipalSource = new(type.InternalName, type.PropertyType, activity.SourceValue) };
            return new(detail, Hash(new { activity.Id, activity.TypeId, activity.Name, activity.AvailableForSelection, activity.Criteria,
                activity.ActivityTemplate, activity.SourceValue, activity.Version, typeVersion = type.Version, typeName = type.Name,
                type.InternalName, type.PropertyType }), null);
        }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException)
        { throw new DirectAssignmentException("activity_configuration_invalid", DirectFailureScope.Catalog); }
    }

    private static IReadOnlyList<DirectCatalogActivity> Label(IEnumerable<DirectCatalogActivity> items)
    {
        var values = items.ToArray(); var labels = new Dictionary<Guid, string>();
        foreach (var group in values.GroupBy(x => x.Detail.Name.Trim().Normalize(NormalizationForm.FormC), StringComparer.OrdinalIgnoreCase).Where(x => x.Count() > 1))
        {
            var ordered = group.OrderBy(x => x.Detail.TypeName, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Detail.Id).ToArray();
            for (var i = 0; i < ordered.Length; i++) labels.Add(ordered[i].Detail.Id, $"Opción {i + 1}");
        }
        return values.Select(x => x with { PresentationLabel = labels.GetValueOrDefault(x.Detail.Id) }).ToArray();
    }
    private static string Hash<T>(T value) => Convert.ToBase64String(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
}
