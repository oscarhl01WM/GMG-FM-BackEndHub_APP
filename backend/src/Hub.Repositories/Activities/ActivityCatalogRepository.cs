using System.Data;
using System.Text.Json;
using Hub.Business.ActivityTypes;
using Hub.Business.Activities;
using Hub.Business.Identity;
using Hub.Models.Activities;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hub.Repositories.Activities;

/// <summary>Persiste el catálogo y coordina la aplicación de respuestas por tipo.</summary>
public sealed class ActivityCatalogRepository(HubDbContext db, IClock clock) : IActivityCatalogRepository, IActivitySynchronizationStore
{
    public async Task<IReadOnlyList<ActivityListItem>> ListAsync(CancellationToken cancellationToken)
    {
        var rows = await (from activity in db.CatalogActivities.AsNoTracking()
                          join type in db.ActivityTypes.AsNoTracking() on activity.TypeId equals type.Id
                          orderby activity.Name select new { Activity = activity, TypeName = type.Name }).ToListAsync(cancellationToken);
        return rows.Select(row =>
        {
            var item = row.Activity;
            var template = ActivityTemplateRules.Read(item.ActivityTemplate);
            var criteria = ActivityTypeQueryService.ReadCriteria(item.Criteria);
            var valid = ActivityTemplateRules.IsValid(template, criteria.FirstOrDefault(), item.SpecialProperties);
            return new ActivityListItem(item.Id, item.TypeId, row.TypeName, item.Name, item.AvailableForSelection,
                item.CreatedBy, item.CreatedAt, item.LastEditedBy, item.LastEditedAt)
                { ConfigurationStatus = valid ? "ready" : "pending_configuration" };
        }).ToArray();
    }

    public async Task<ActivityDetail?> FindAsync(Guid id, CancellationToken cancellationToken)
    {
        var result = await (from activity in db.CatalogActivities.AsNoTracking()
                            join type in db.ActivityTypes.AsNoTracking() on activity.TypeId equals type.Id
                            where activity.Id == id
                            select new { Activity = activity, TypeName = type.Name, type.InternalName, type.PropertyType }).SingleOrDefaultAsync(cancellationToken);
        if (result is null) return null;
        var item = result.Activity;
        var template = ActivityTemplateRules.Read(item.ActivityTemplate);
        var criteria = ActivityTypeQueryService.ReadCriteria(item.Criteria);
        var valid = ActivityTemplateRules.IsValid(template, criteria.FirstOrDefault(), item.SpecialProperties);
        return new ActivityDetail(item.Id, item.TypeId, result.TypeName, item.Name, item.AvailableForSelection,
            ActivityTypeQueryService.ReadSpecialProperties(item.SpecialProperties, true), criteria,
            Convert.ToBase64String(item.Version), item.CreatedBy, item.CreatedAt,
            item.LastEditedBy, item.LastEditedAt) { ActivityTemplate = template, PrincipalSource = new(result.InternalName, result.PropertyType, item.SourceValue), ConfigurationStatus = valid ? "ready" : "pending_configuration",
                ConfigurationIssues = valid ? [] : criteria.FirstOrDefault()?.Kind != "modules" && template.Modules?.Count > 0
                    ? ["Quita los módulos o selecciona el criterio de completitud de módulos."]
                    : ["Completa el criterio y los módulos requeridos."] };
    }

    public async Task<ActivityConfigurationWriteResult> UpdateTemplateAsync(Guid id, byte[] expectedVersion,
        ActivityTemplateView template, ActivityCriterion criterion, Guid actorId, CancellationToken cancellationToken)
    {
        if (db.ChangeTracker.HasChanges()) throw new InvalidOperationException("El contexto contiene cambios pendientes.");
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var locked = await LockEditableAsync(id, cancellationToken);
        if (locked.Error is { } error) return error;
        var activity = locked.Activity!;
        if (!activity.Version.SequenceEqual(expectedVersion)) return ActivityConfigurationWriteResult.Conflict;
        if (!ActivityTemplateRules.IsValid(template, criterion, activity.SpecialProperties)) return ActivityConfigurationWriteResult.Invalid;
        db.Entry(activity).Property(item => item.Version).OriginalValue = expectedVersion;
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        activity.UpdateActivityConfiguration(JsonSerializer.Serialize(template, options), JsonSerializer.Serialize(new[] { criterion }, options), actorId, clock.UtcNow);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return ActivityConfigurationWriteResult.Saved;
        }
        catch (DbUpdateConcurrencyException) { db.ChangeTracker.Clear(); return ActivityConfigurationWriteResult.Conflict; }
    }

    public async Task<ActivityConfigurationWriteResult> UpdateAsync(Guid id, byte[] expectedVersion,
        string specialProperties, string criteria, Guid actorId, CancellationToken cancellationToken)
    {
        if (db.ChangeTracker.HasChanges()) throw new InvalidOperationException("El contexto contiene cambios pendientes.");
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var locked = await LockEditableAsync(id, cancellationToken);
        if (locked.Error is { } error) return error;
        var activity = locked.Activity!;
        if (!activity.Version.SequenceEqual(expectedVersion)) return ActivityConfigurationWriteResult.Conflict;
        if (!ActivityConfigurationRules.IsValid(activity.SpecialProperties, specialProperties))
            return ActivityConfigurationWriteResult.Invalid;
        try { _ = ActivityTypeQueryService.ReadCriteria(criteria); }
        catch (InvalidOperationException) { return ActivityConfigurationWriteResult.Invalid; }
        db.Entry(activity).Property(item => item.Version).OriginalValue = expectedVersion;
        activity.UpdateConfiguration(specialProperties, criteria, actorId, clock.UtcNow);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return ActivityConfigurationWriteResult.Saved;
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return ActivityConfigurationWriteResult.Conflict;
        }
    }

    private async Task<(CatalogActivity? Activity, ActivityConfigurationWriteResult? Error)> LockEditableAsync(
        Guid id, CancellationToken cancellationToken)
    {
        // Solo se usa para identificar el tipo; se relee después de adquirir los bloqueos.
        var initial = await db.CatalogActivities.FromSqlInterpolated(
            $"SELECT * FROM [CATALOG_ACTIVITY] WITH (READUNCOMMITTED) WHERE [Id] = {id}")
            .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (initial is null) return (null, ActivityConfigurationWriteResult.NotFound);
        var type = await db.ActivityTypes.FromSqlInterpolated(
            $"SELECT * FROM [ACTIVITY_TYPE] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {initial.TypeId}")
            .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (type is null) return (null, ActivityConfigurationWriteResult.Conflict);
        var activity = await db.CatalogActivities.FromSqlInterpolated(
            $"SELECT * FROM [CATALOG_ACTIVITY] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {id}")
            .SingleOrDefaultAsync(cancellationToken);
        if (activity is null || activity.TypeId != initial.TypeId) return (null, ActivityConfigurationWriteResult.Conflict);
        if (await db.ActivityAssignments.AsNoTracking().AnyAsync(
            x => x.ActivityId == id && x.Status == (int)Hub.Models.RouteAssignments.ActivityAssignmentStatus.Active, cancellationToken))
            return (null, ActivityConfigurationWriteResult.Assigned);
        return (activity, null);
    }

    public async Task<long> ReserveGenerationAsync(Guid typeId, CancellationToken cancellationToken)
    {
        var connection = db.Database.GetDbConnection();
        var opened = connection.State != ConnectionState.Open;
        if (opened) await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "UPDATE [ACTIVITY_TYPE] SET [ActivitySyncGeneration] = [ActivitySyncGeneration] + 1 OUTPUT INSERTED.[ActivitySyncGeneration] WHERE [Id] = @id";
            var parameter = command.CreateParameter();
            parameter.ParameterName = "@id";
            parameter.Value = typeId;
            command.Parameters.Add(parameter);
            var result = await command.ExecuteScalarAsync(cancellationToken);
            if (result is not long generation) throw new InvalidOperationException("No se encontró el tipo de actividad.");
            return generation;
        }
        finally
        {
            if (opened) await db.Database.CloseConnectionAsync();
        }
    }

    public Task<ActivitySynchronizationApplyResult> ApplyAsync(Guid typeId, long generation,
        IReadOnlyList<ActivitySourceOption> options, Guid actorId, CancellationToken cancellationToken) =>
        ApplyCoreAsync(typeId, generation, null, options, actorId, cancellationToken);

    public Task<ActivitySynchronizationApplyResult> ApplyWithCriterionAsync(Guid typeId, long generation, string expectedCriteria,
        IReadOnlyList<ActivitySourceOption> options, Guid actorId, CancellationToken cancellationToken) =>
        ApplyCoreAsync(typeId, generation, expectedCriteria, options, actorId, cancellationToken);

    private async Task<ActivitySynchronizationApplyResult> ApplyCoreAsync(Guid typeId, long generation, string? expectedCriteria,
        IReadOnlyList<ActivitySourceOption> options, Guid actorId, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var type = await db.ActivityTypes.FromSqlInterpolated(
            $"SELECT * FROM [ACTIVITY_TYPE] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {typeId}")
            .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (type is null || type.ActivitySyncGeneration != generation)
            return ActivitySynchronizationApplyResult.Obsolete;
        if (expectedCriteria is not null && !string.Equals(type.DefaultCriteria, expectedCriteria, StringComparison.Ordinal))
            return ActivitySynchronizationApplyResult.TypeChanged;

        var activities = await db.CatalogActivities.Where(item => item.TypeId == typeId).ToListAsync(cancellationToken);
        var hashes = activities.ToDictionary(item => Convert.ToHexString(item.SourceValueHash), item => item.SourceValue, StringComparer.Ordinal);
        var incoming = new Dictionary<string, ActivitySourceOption>(StringComparer.Ordinal);
        foreach (var option in options)
        {
            if (option.Value is null || option.Label is null || !incoming.TryAdd(option.Value, option))
                return ActivitySynchronizationApplyResult.Invalid;
            var hash = Convert.ToHexString(CatalogActivity.SourceHash(option.Value));
            if (hashes.TryGetValue(hash, out var sameHash) && !string.Equals(sameHash, option.Value, StringComparison.Ordinal))
                return ActivitySynchronizationApplyResult.Invalid;
            hashes[hash] = option.Value;
        }

        var now = clock.UtcNow;
        var snapshot = activities.Select(item => new Activity(item.Id, item.TypeId, item.SourceValue,
            item.Name, item.AvailableForSelection, item.CreatedBy, item.CreatedAt, item.LastEditedBy, item.LastEditedAt)).ToArray();
        var reconciled = new ReconcileActivitiesService(Guid.NewGuid)
            .Reconcile(typeId, snapshot, options, actorId, now, true);
        var existing = activities.ToDictionary(item => item.Id);
        foreach (var item in reconciled.Activities)
        {
            if (existing.TryGetValue(item.Id, out var current))
                current.ApplySource(item.Name, item.AvailableForSelection, actorId, now);
            else
                db.CatalogActivities.Add(new CatalogActivity(item.Id, typeId, item.SourceValue, item.Name,
                    item.AvailableForSelection, type.SpecialProperties, type.DefaultCriteria,
                    actorId, now));
        }
        var changed = reconciled.Created > 0 || reconciled.Updated > 0;

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return changed ? ActivitySynchronizationApplyResult.Updated : ActivitySynchronizationApplyResult.Unchanged;
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync(cancellationToken);
            db.ChangeTracker.Clear();
            return ActivitySynchronizationApplyResult.Conflict;
        }
    }
}
