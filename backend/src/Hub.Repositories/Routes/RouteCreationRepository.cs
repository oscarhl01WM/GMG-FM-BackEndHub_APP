using System.Data;
using Hub.Business.Routes;
using Hub.Models.Routes;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Hub.Repositories.Routes;

/// <summary>Persiste versiones sin consultar ni modificar asignaciones.</summary>
public sealed class RouteCreationRepository(HubDbContext db) : IRouteStore
{
    public async Task<IReadOnlyList<RouteTypeOption>> GetTypesAsync(CancellationToken cancellationToken) =>
        await db.ActivityTypes.AsNoTracking().OrderBy(x => x.Name)
            .Select(x => new RouteTypeOption(x.Id, x.Name, x.IsPlaceholder)).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<RouteActivityOption>> GetActivitiesAsync(CancellationToken cancellationToken) =>
        await (from activity in db.CatalogActivities.AsNoTracking()
               join type in db.ActivityTypes.AsNoTracking() on activity.TypeId equals type.Id
               where activity.AvailableForSelection
               orderby activity.Name
               select new RouteActivityOption(activity.Id, activity.Name, type.Id, type.Name, type.IsPlaceholder))
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<RouteVersionView>> ListAsync(bool includeInactive, CancellationToken cancellationToken)
    {
        var versions = await db.RouteVersions.AsNoTracking().Where(x => includeInactive || x.IsActive)
            .OrderBy(x => x.Name).ThenBy(x => x.VersionNumber).ToListAsync(cancellationToken);
        var result = new List<RouteVersionView>();
        foreach (var version in versions) result.Add(await ToViewAsync(version, cancellationToken));
        return result;
    }

    public async Task<RouteVersionView?> FindAsync(Guid versionId, CancellationToken cancellationToken)
    {
        var version = await db.RouteVersions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == versionId, cancellationToken);
        return version is null ? null : await ToViewAsync(version, cancellationToken);
    }

    public async Task<RouteCopyPreview?> PreviewAsync(Guid versionId, CancellationToken cancellationToken)
    {
        var source = await FindAsync(versionId, cancellationToken);
        if (source is null) return null;
        var available = source.Activities.Where(x => x.AvailableForSelection).ToArray();
        var omitted = source.Activities.Where(x => !x.AvailableForSelection)
            .Select(x => new OmittedRouteActivity(x.ActivityId, x.Name)).ToArray();
        var conflicts = available.GroupBy(x => x.ActivityId)
            .Where(x => x.Count() > 1 && !x.First().IsPlaceholder).Select(x => x.Key).ToArray();
        return new(source, available, source.Requirements, omitted, conflicts);
    }

    public async Task<RouteWriteResult> CreateAsync(Guid actorId, RouteWriteInput input, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var selections = await LockSelectionsAsync(input.Activities!, input.Requirements!, cancellationToken);
        if (selections.Error is not null) return new(selections.Error);
        if (selections.Activities.Any(x => !x.AvailableForSelection)) return new("selection_unavailable");
        if (input.Requirements!.Any(x => !selections.Types[x.TypeId])) return new("requirement_not_allowed");
        if (HasForbiddenRepetition(input.Activities!, selections)) return new("repetition_not_allowed");
        var routeId = Guid.NewGuid();
        var key = RouteNamePolicy.ComparisonKey(input.Name!);
        if (!await ReserveNameAsync(routeId, key, cancellationToken)) return new("duplicate_name");
        var now = DateTimeOffset.UtcNow;
        var route = new Route(routeId, actorId, now);
        var version = new RouteVersion(Guid.NewGuid(), routeId, 1, input.Name!, true, null, actorId, now);
        db.Routes.Add(route);
        db.RouteVersions.Add(version);
        AddElements(version.Id, input.Activities!, input.Requirements!);
        await db.SaveChangesAsync(cancellationToken);
        var saved = await FindAsync(version.Id, cancellationToken) ?? throw new InvalidOperationException("No fue posible recuperar la ruta creada.");
        await transaction.CommitAsync(cancellationToken);
        return new("created", saved);
    }

    public async Task<RouteWriteResult> CopyAsync(Guid actorId, Guid versionId, RouteCopyInput input, CancellationToken cancellationToken)
    {
        var initial = await db.RouteVersions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == versionId, cancellationToken);
        if (initial is null) return new("not_found");
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var selections = await LockSelectionsAsync(input.Activities!, input.Requirements!, cancellationToken);
        if (selections.Error is not null) return new(selections.Error);
        // El bloqueo de la ruta serializa números incluso para fuentes distintas de la misma ruta.
        var route = await db.Routes.FromSqlInterpolated($"SELECT * FROM [ROUTE] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {initial.RouteId}")
            .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        var source = await db.RouteVersions.FromSqlInterpolated($"SELECT * FROM [ROUTE_VERSION] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {versionId}")
            .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (route is null || source is null || source.RouteId != initial.RouteId) return new("not_found");
        if (!source.Version.SequenceEqual(Convert.FromBase64String(input.SourceVersion!))) return new("stale_version");

        var sourceActivities = await db.RouteVersionActivities.AsNoTracking().Where(x => x.RouteVersionId == versionId).ToListAsync(cancellationToken);
        var sourceRequirements = await db.RouteVersionRequirements.AsNoTracking().Where(x => x.RouteVersionId == versionId).ToListAsync(cancellationToken);
        if (input.Activities!.Any(x => x.SourceElementId.HasValue && !sourceActivities.Any(y => y.Id == x.SourceElementId && y.ActivityId == x.ActivityId)) ||
            input.Requirements!.Any(x => x.SourceElementId.HasValue && !sourceRequirements.Any(y => y.Id == x.SourceElementId && y.ActivityTypeId == x.TypeId)))
            return new("invalid_input");
        // Solo se conservan requisitos desmarcados si proceden de la versión original.
        if (input.Requirements!.Any(x => !x.SourceElementId.HasValue && !selections.Types[x.TypeId]))
            return new("requirement_not_allowed");

        var availableIds = selections.Activities.Where(x => x.AvailableForSelection).Select(x => x.Id).ToHashSet();
        var omitted = selections.Activities.Where(x => !x.AvailableForSelection)
            .Select(x => new OmittedRouteActivity(x.Id, x.Name)).ToArray();
        var kept = input.Activities!.Where(x => availableIds.Contains(x.ActivityId)).ToArray();
        if (kept.Length + input.Requirements!.Count == 0) return new("empty_after_omissions", null, omitted);
        if (HasForbiddenRepetition(kept, selections)) return new("repetition_not_allowed");
        var key = RouteNamePolicy.ComparisonKey(input.Name!);
        if (!await ReserveNameAsync(source.RouteId, key, cancellationToken)) return new("duplicate_name");
        var number = await db.RouteVersions.Where(x => x.RouteId == source.RouteId).MaxAsync(x => x.VersionNumber, cancellationToken) + 1;
        var copy = new RouteVersion(Guid.NewGuid(), source.RouteId, number, input.Name!, source.IsActive, source.Id, actorId, DateTimeOffset.UtcNow);
        db.RouteVersions.Add(copy);
        AddElements(copy.Id, kept, input.Requirements);
        await db.SaveChangesAsync(cancellationToken);
        var saved = await FindAsync(copy.Id, cancellationToken) ?? throw new InvalidOperationException("No fue posible recuperar la versión creada.");
        await transaction.CommitAsync(cancellationToken);
        return new("created", saved, omitted);
    }

    public async Task<RouteWriteResult> SetStatusAsync(Guid versionId, RouteStatusInput input, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var version = await db.RouteVersions.FromSqlInterpolated($"SELECT * FROM [ROUTE_VERSION] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {versionId}")
            .SingleOrDefaultAsync(cancellationToken);
        if (version is null) return new("not_found");
        var token = Convert.FromBase64String(input.Version!);
        if (!version.Version.SequenceEqual(token)) return new("stale_version");
        db.Entry(version).Property(x => x.Version).OriginalValue = token;
        version.SetStatus(input.IsActive);
        try { await db.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateConcurrencyException) { db.ChangeTracker.Clear(); return new("stale_version"); }
        var saved = await FindAsync(version.Id, cancellationToken) ?? throw new InvalidOperationException("No fue posible recuperar la versión actualizada.");
        await transaction.CommitAsync(cancellationToken);
        return new("updated", saved);
    }

    private async Task<RouteVersionView> ToViewAsync(RouteVersion version, CancellationToken cancellationToken)
    {
        var activities = await (from element in db.RouteVersionActivities.AsNoTracking()
            join activity in db.CatalogActivities.AsNoTracking() on element.ActivityId equals activity.Id
            join type in db.ActivityTypes.AsNoTracking() on activity.TypeId equals type.Id
            where element.RouteVersionId == version.Id orderby element.Position
            select new RouteActivityView(element.Id, activity.Id, activity.Name, type.Id,
                activity.AvailableForSelection, element.Position, type.IsPlaceholder)).ToListAsync(cancellationToken);
        var requirements = await (from element in db.RouteVersionRequirements.AsNoTracking()
            join type in db.ActivityTypes.AsNoTracking() on element.ActivityTypeId equals type.Id
            where element.RouteVersionId == version.Id orderby element.Position
            select new RouteRequirementView(element.Id, type.Id, type.Name, element.Position)).ToListAsync(cancellationToken);
        return new(version.RouteId, version.Id, version.VersionNumber, version.Name, version.IsActive, version.BasedOnVersionId,
            version.CreatedByUserId, version.CreatedAt, Convert.ToBase64String(version.Version), activities, requirements);
    }

    private sealed record LockedActivity(Guid Id, Guid TypeId, string Name, bool AvailableForSelection);
    private sealed record LockedSelections(IReadOnlyList<LockedActivity> Activities, IReadOnlyDictionary<Guid, bool> Types, string? Error = null);

    private async Task<LockedSelections> LockSelectionsAsync(IReadOnlyList<RouteActivityInput> activities,
        IReadOnlyList<RouteRequirementInput> requirements, CancellationToken cancellationToken)
    {
        var activityIds = activities.Select(x => x.ActivityId).Distinct().ToArray();
        var initial = await db.CatalogActivities.AsNoTracking().Where(x => activityIds.Contains(x.Id))
            .Select(x => new LockedActivity(x.Id, x.TypeId, x.Name, x.AvailableForSelection)).ToListAsync(cancellationToken);
        if (initial.Count != activityIds.Length) return new([], new Dictionary<Guid, bool>(), "selection_unavailable");
        var typeIds = initial.Select(x => x.TypeId).Concat(requirements.Select(x => x.TypeId)).Distinct().OrderBy(x => x).ToArray();
        var types = new Dictionary<Guid, bool>();
        foreach (var id in typeIds)
        {
            var type = await db.ActivityTypes.FromSqlInterpolated($"SELECT * FROM [ACTIVITY_TYPE] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {id}")
                .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
            if (type is null) return new([], types, "invalid_input");
            types[id] = type.IsPlaceholder;
        }
        var current = await db.CatalogActivities.AsNoTracking().Where(x => activityIds.Contains(x.Id))
            .Select(x => new LockedActivity(x.Id, x.TypeId, x.Name, x.AvailableForSelection)).ToListAsync(cancellationToken);
        if (current.Count != activityIds.Length || current.Any(x => !types.ContainsKey(x.TypeId))) return new([], types, "selection_unavailable");
        return new(current, types);
    }

    private static bool HasForbiddenRepetition(IReadOnlyList<RouteActivityInput> inputs, LockedSelections selections)
    {
        var byId = selections.Activities.ToDictionary(x => x.Id);
        return inputs.GroupBy(x => x.ActivityId).Any(group => group.Count() > 1 && !selections.Types[byId[group.Key].TypeId]);
    }

    private void AddElements(Guid versionId, IReadOnlyList<RouteActivityInput> activities, IReadOnlyList<RouteRequirementInput> requirements)
    {
        db.RouteVersionActivities.AddRange(activities.Select(x => new RouteVersionActivity(Guid.NewGuid(), versionId, x.ActivityId, x.Position)));
        db.RouteVersionRequirements.AddRange(requirements.Select(x => new RouteVersionRequirement(Guid.NewGuid(), versionId, x.TypeId, x.Position)));
    }

    private async Task<bool> ReserveNameAsync(Guid routeId, string key, CancellationToken cancellationToken)
    {
        var hash = RouteNamePolicy.Hash(key);
        var resource = "RUT02:name:" + Convert.ToHexString(hash);
        var connection = db.Database.GetDbConnection();
        await using var command = connection.CreateCommand();
        command.Transaction = db.Database.CurrentTransaction!.GetDbTransaction();
        command.CommandText = "DECLARE @result int; EXEC @result = sys.sp_getapplock @Resource = @resource, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 10000; SELECT @result;";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "@resource";
        parameter.Value = resource;
        command.Parameters.Add(parameter);
        if (Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken)) < 0)
            throw new InvalidOperationException("No fue posible reservar el nombre de la ruta.");
        var candidates = await db.RouteNameReservations.FromSqlInterpolated($"SELECT * FROM [ROUTE_NAME_RESERVATION] WHERE [KeyHash] = {hash}")
            .AsNoTracking().ToListAsync(cancellationToken);
        var existing = candidates.FirstOrDefault(x => string.Equals(x.ComparisonKey, key, StringComparison.Ordinal));
        if (existing is not null) return existing.RouteId == routeId;
        db.RouteNameReservations.Add(new RouteNameReservation(Guid.NewGuid(), routeId, key, hash));
        return true;
    }
}
