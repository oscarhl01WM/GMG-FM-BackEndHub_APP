using Hub.Business.ActivityTracking;
using Hub.Business.Students;
using Hub.Models.Students;

namespace Hub.Business.Reports;

/// <summary>Orquesta autorización, caché y agregados sin consultar CRM directamente.</summary>
public sealed class ActivityTrackingReportService(IStudentDirectoryRepository students, StudentCacheService cache,
    ReportAuthorization authorization, IActivityTrackingReportQuery query, ICoordinationReferenceService coordinationReferences)
{
    public Task<ReportPage> ListAsync(Guid actorId, ActivityTrackingReportParameters request, CancellationToken cancellationToken) =>
        ListCoreAsync(actorId, request, false, null, cancellationToken);

    public Task<ReportPage> ListForExportAsync(Guid actorId, ActivityTrackingReportParameters request, CancellationToken cancellationToken) =>
        ListCoreAsync(actorId, request, true, null, cancellationToken);

    public Task<ReportPage> ListForExportAsync(Guid actorId, ActivityTrackingReportParameters request,
        IReadOnlySet<Guid> authorizedBusinesses, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(authorizedBusinesses);
        return ListCoreAsync(actorId, request, true, authorizedBusinesses, cancellationToken);
    }

    private async Task<ReportPage> ListCoreAsync(Guid actorId, ActivityTrackingReportParameters request,
        bool forExport, IReadOnlySet<Guid>? authorizedBusinesses, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Page < 1 || request.PageSize is not (10 or 25 or 50) ||
            request.RouteId == Guid.Empty || request.ActivityTypeId == Guid.Empty ||
            request.WithoutRoute && request.RouteId is not null ||
            request.Period is { } period && (string.IsNullOrWhiteSpace(period) || period.Length > 450) ||
            request.CoordinatorId is { } token && (string.IsNullOrWhiteSpace(token) || token.Length > 4096))
            throw new ArgumentException("Parámetros de consulta inválidos.");
        await authorization.AuthorizeAsync(actorId, [], cancellationToken);
        string? selectedOwner = null;
        if (request.CoordinatorId is not null)
            selectedOwner = coordinationReferences.Unprotect(actorId, request.CoordinatorId)
                ?? throw new ArgumentException("Coordinación inválida.");
        var references = await students.ListAsync(cancellationToken);
        var permitted = (await authorization.AuthorizeAsync(actorId, references.Select(item => item.Id).ToArray(), cancellationToken)).ToHashSet();
        var readable = references.Where(item => permitted.Contains(item.Id) && (authorizedBusinesses is null || authorizedBusinesses.Contains(item.Id))).ToArray();
        var cached = await cache.ReadAsync(readable.Select(item => item.Id).ToArray(), cancellationToken, StudentCacheReadScope.Report);
        if (cached.Pending) throw new StudentCachePendingException();
        if (cached.Unavailable) throw new StudentCacheUnavailableException();
        var active = new Dictionary<Guid, StudentCrmCacheRecord>();
        var partial = cached.Partial;
        foreach (var reference in readable)
        {
            if (!cached.Profiles.TryGetValue(reference.Id, out var profile)) continue;
            if (!reference.MatchesCache(profile)) { partial = true; continue; }
            if (profile.DealState != StudentCacheComponentState.Available || profile.State != "Activo") continue;
            if (profile.Archived != false || string.IsNullOrWhiteSpace(profile.Pipeline)) { partial = true; continue; }
            active.Add(reference.Id, profile);
        }
        if (partial && active.Count == 0 && readable.Length > 0) throw new StudentCacheUnavailableException();
        var snapshot = await query.ReadAsync(active.Keys.ToArray(), cancellationToken);
        if (snapshot.Assignments.Any(item => !active.ContainsKey(item.BusinessId)))
            throw new InvalidOperationException("La consulta devolvió una asignación fuera del alcance autorizado.");
        var selected = active.Where(item => (request.Period is null || string.Equals(item.Value.Period, request.Period, StringComparison.Ordinal)) &&
                (selectedOwner is null || string.Equals(item.Value.CoordinatorId, selectedOwner, StringComparison.Ordinal)))
            .Select(item => item.Key).ToHashSet();
        var aggregate = ActivityTrackingReportAggregation.Build(snapshot, selected);
        var matching = aggregate.Rows.Where(row =>
            (!request.WithoutRoute || row.RouteId is null) && (request.RouteId is null || row.RouteId == request.RouteId) &&
            (request.ActivityTypeId is null || row.ActivityTypeId == request.ActivityTypeId)).ToArray();
        var totalRows = matching.Length;
        var totalPages = (int)Math.Ceiling(totalRows / (double)request.PageSize);
        var offset = (long)(request.Page - 1) * request.PageSize;
        var page = forExport ? matching : offset >= totalRows ? [] : matching.Skip((int)offset).Take(request.PageSize).ToArray();
        var routes = snapshot.Versions.GroupBy(version => version.RouteId)
            .Select(group => new ReportIdOption(group.Key, group.OrderByDescending(version => version.Number)
                .ThenBy(version => version.VersionId).First().Name))
            .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ThenBy(item => item.Id).ToArray();
        var activityTypes = aggregate.Rows.GroupBy(row => row.ActivityTypeId)
            .Select(group => new ReportIdOption(group.Key, group.First().ActivityTypeName))
            .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ThenBy(item => item.Id).ToArray();
        var periods = active.Values.Select(profile => profile.Period).Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.OrdinalIgnoreCase)
            .ThenBy(value => value, StringComparer.Ordinal).Select(value => new ReportValueOption(value!, value!)).ToArray();
        var coordinators = active.Values.Select(profile => profile.CoordinatorId).Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal).Select(id => new { Id = id!, Name = cached.Owners.TryGetValue(id!, out var owner)
                && !string.IsNullOrWhiteSpace(owner.Name) ? owner.Name : "No disponible" })
            .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ThenBy(item => item.Id, StringComparer.Ordinal)
            .Select(item => new ReportCoordinatorOption(item.Id == selectedOwner ? request.CoordinatorId! : coordinationReferences.Protect(actorId, item.Id), item.Name!)).ToArray();
        return new(page, request.Page, request.PageSize, totalRows, totalPages,
            new(periods, routes, activityTypes, coordinators), new(partial || aggregate.Partial,
                cached.OldestAffectedAtUtc is not null, cached.OldestAffectedAtUtc));
    }
}
