using Hub.Business.ActivityTracking;
using Hub.Business.RouteAssignments;
using Hub.Business.Students;
using Hub.Models.Students;

namespace Hub.Business.Reports;

/// <summary>Consulta autorizada de negocios y sus indicadores existentes de ruta.</summary>
public sealed class StudentRouteProgressReportService(IStudentDirectoryRepository students, StudentCacheService cache,
    ReportAuthorization authorization, IRouteProgressSource progress, ICoordinationReferenceService coordinationReferences,
    string? pipelineId)
{
    private static readonly HashSet<string> States = ["Activo", "Egresado", "Excluido", "Retiro voluntario"];
    private static readonly HashSet<string> TrackingStates =
        ["green", "yellow", "orange", "red", "no_results", "insufficient_results", "no_route"];
    private sealed record Business(StudentCrmCacheRecord Profile, IndividualValue Name, IndividualValue Identification,
        IndividualValue Specialty, IndividualValue Coordination);

    public Task<StudentRouteProgressPage> ListAsync(Guid actorId, StudentRouteProgressRequest request,
        CancellationToken cancellationToken) => ListCoreAsync(actorId, request, false, null, cancellationToken);

    public Task<StudentRouteProgressPage> ListForExportAsync(Guid actorId, StudentRouteProgressRequest request,
        CancellationToken cancellationToken) => ListCoreAsync(actorId, request, true, null, cancellationToken);

    public Task<StudentRouteProgressPage> ListForExportAsync(Guid actorId, StudentRouteProgressRequest request,
        IReadOnlySet<Guid> authorizedBusinesses, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(authorizedBusinesses);
        return ListCoreAsync(actorId, request, true, authorizedBusinesses, cancellationToken);
    }

    private async Task<StudentRouteProgressPage> ListCoreAsync(Guid actorId, StudentRouteProgressRequest request,
        bool forExport, IReadOnlySet<Guid>? authorizedBusinesses, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Page < 1 || request.PageSize is not (10 or 25 or 50) ||
            request.BusinessState != "all" && !States.Contains(request.BusinessState) ||
            request.Period is not null && (string.IsNullOrWhiteSpace(request.Period) || request.Period.Length > 450) ||
            request.TrackingStatus is not null && !TrackingStates.Contains(request.TrackingStatus))
            throw new ArgumentException("Parámetros de consulta inválidos.");
        await authorization.AuthorizeAsync(actorId, [], cancellationToken);
        if (string.IsNullOrWhiteSpace(pipelineId)) throw new StudentCacheUnavailableException();

        var references = await students.ListAsync(cancellationToken);
        var permitted = (await authorization.AuthorizeAsync(actorId, references.Select(x => x.Id).ToArray(), cancellationToken)).ToHashSet();
        var readable = references.Where(x => permitted.Contains(x.Id) && (authorizedBusinesses is null || authorizedBusinesses.Contains(x.Id))).ToArray();
        var cached = await cache.ReadAsync(readable.Select(x => x.Id).ToArray(), cancellationToken, StudentCacheReadScope.IndividualResults);
        if (cached.Pending) throw new StudentCachePendingException();
        if (cached.Unavailable) throw new StudentCacheUnavailableException();
        var partial = cached.Partial;
        var businesses = new Dictionary<Guid, Business>();
        foreach (var reference in readable)
        {
            if (!cached.Profiles.TryGetValue(reference.Id, out var profile)) { partial = true; continue; }
            if (!reference.MatchesCache(profile)) { partial = true; continue; }
            if (profile.DealState == StudentCacheComponentState.Excluded)
            {
                if (profile.Archived == false && string.Equals(profile.Pipeline, pipelineId, StringComparison.Ordinal)) partial = true;
                continue;
            }
            if (profile.DealState != StudentCacheComponentState.Available) { partial = true; continue; }
            if (profile.Archived == true) continue;
            if (!States.Contains(profile.State ?? "") || profile.Archived != false ||
                !string.Equals(profile.Pipeline, pipelineId, StringComparison.Ordinal))
            { partial = true; continue; }
            var name = string.Join(" ", new[] { profile.FirstName?.Trim(), profile.LastName?.Trim() }.Where(x => !string.IsNullOrEmpty(x)));
            var coord = string.IsNullOrWhiteSpace(profile.CoordinatorId) ? new IndividualValue("missing") :
                cached.Owners.TryGetValue(profile.CoordinatorId, out var owner) && owner.State == StudentCacheComponentState.Available
                    ? Present(owner.Name) : new IndividualValue("unavailable");
            businesses.Add(reference.Id, new(profile, Present(name), Present(profile.Identification),
                Present(string.IsNullOrWhiteSpace(profile.TechnicalSpecialty) ? profile.Specialty : profile.TechnicalSpecialty), coord));
        }
        if (partial && businesses.Count == 0 && readable.Length > 0) throw new StudentCacheUnavailableException();

        IReadOnlyDictionary<Guid, RouteProgressSummary> summaries;
        try
        {
            var combined = new Dictionary<Guid, RouteProgressSummary>();
            foreach (var batch in businesses.Keys.Chunk(25))
            {
                var values = await progress.ReadAsync(actorId, batch, cancellationToken);
                if (values.Keys.Any(id => !batch.Contains(id)))
                    throw new InvalidOperationException("Resultado fuera del ámbito autorizado.");
                foreach (var (id, value) in values) combined.Add(id, value);
            }
            summaries = combined;
        }
        catch (UnauthorizedAccessException) { throw; }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception) when (!forExport) { summaries = new Dictionary<Guid, RouteProgressSummary>(); }
        if (summaries.Keys.Any(id => !businesses.ContainsKey(id))) throw new InvalidOperationException("Resultado fuera del ámbito autorizado.");
        var unavailable = new RouteProgressSummary(new("unavailable", null, null, null), "unavailable", new("unavailable", null));
        RouteProgressSummary Summary(Guid id) => summaries.TryGetValue(id, out var item) ? item : unavailable;

        string? selectedOwner = null;
        if (!string.IsNullOrEmpty(request.Coordination) && request.Coordination != "all")
        {
            if (!request.Coordination.StartsWith("ref:", StringComparison.Ordinal) || request.Coordination.Length > 4096)
                throw new ArgumentException("Coordinación inválida.");
            selectedOwner = coordinationReferences.Unprotect(actorId, request.Coordination[4..])
                ?? throw new TrackingReferenceStaleException("coordination_reference_stale");
            if (!businesses.Values.Any(x => string.Equals(x.Profile.CoordinatorId, selectedOwner, StringComparison.Ordinal)))
            {
                if (partial) throw new StudentCacheUnavailableException();
                throw new TrackingReferenceStaleException("coordination_reference_stale");
            }
        }
        if (request.Period is not null && !businesses.Values.Any(x => string.Equals(x.Profile.Period, request.Period, StringComparison.Ordinal)))
        {
            if (partial) throw new StudentCacheUnavailableException();
            throw new ArgumentException("Período inválido.");
        }
        var routeOptionsPartial = businesses.Keys.Any(id => Summary(id).CurrentRoute?.Status is null or "unavailable");
        Guid? selectedRoute = null;
        if (request.Route is not null && request.Route != "none")
        {
            if (!request.Route.StartsWith("ref:", StringComparison.Ordinal) ||
                !Guid.TryParse(request.Route[4..], out var parsed) || parsed == Guid.Empty) throw new ArgumentException("Ruta inválida.");
            if (!businesses.Keys.Any(id => Summary(id).CurrentRoute is { Status: "available" } r && r.VersionId == parsed))
            {
                if (partial || routeOptionsPartial) throw new StudentCacheUnavailableException();
                throw new TrackingReferenceStaleException("route_reference_stale");
            }
            selectedRoute = parsed;
        }

        var readableById = readable.ToDictionary(item => item.Id);
        bool routePartial = false, trackingPartial = false;
        var rows = new List<StudentRouteProgressItem>();
        foreach (var (id, business) in businesses)
        {
            var p = business.Profile;
            if (request.BusinessState != "all" && p.State != request.BusinessState) continue;
            if (selectedOwner is not null && !string.Equals(p.CoordinatorId, selectedOwner, StringComparison.Ordinal)) continue;
            if (request.Period is not null && !string.Equals(p.Period, request.Period, StringComparison.Ordinal)) continue;
            var summary = Summary(id);
            var route = summary.CurrentRoute ?? new CurrentRouteValue("unavailable", null);
            bool routeUnknown = request.Route is not null && route.Status == "unavailable";
            bool trackingUnknown = request.TrackingStatus is not null && summary.TrackingStatus == "unavailable";
            bool routeFalse = request.Route == "none" && route.Status == "available" ||
                selectedRoute is not null && route.Status != "unavailable" && route.VersionId != selectedRoute;
            bool trackingFalse = request.TrackingStatus is not null && !trackingUnknown && summary.TrackingStatus != request.TrackingStatus;
            if (routeFalse || trackingFalse) continue;
            if (routeUnknown || trackingUnknown) { routePartial |= routeUnknown; trackingPartial |= trackingUnknown; continue; }
            rows.Add(new(id, business.Name, business.Identification, business.Specialty, business.Coordination,
                Present(p.Period), p.State!, route, summary.RouteProgress, summary.TrackingStatus,
                Present(p.FirstName), Present(p.LastName), Present(p.Email), Present(p.Phone),
                Present(id.ToString()), Present(readableById[id].HubspotDealId), Present(readableById[id].HubspotContactId),
                Present(readableById[id].AssociationGeneration.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                Present(p.Pipeline), Present(p.TechnicalSpecialty), Present(p.Specialty),
                Present(p.Archived is null ? null : p.Archived.Value ? "Sí" : "No")));
        }
        var sorted = rows.OrderBy(x => x.Student.Value, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.RowId).ToArray();
        var totalPages = (int)Math.Ceiling(sorted.Length / (double)request.PageSize);
        var page = Math.Min(request.Page, Math.Max(1, totalPages));
        var entries = forExport ? sorted : sorted.Skip((page - 1) * request.PageSize).Take(request.PageSize).ToArray();
        var ownerEntries = businesses.Values.Where(x => !string.IsNullOrWhiteSpace(x.Profile.CoordinatorId))
            .GroupBy(x => x.Profile.CoordinatorId!, StringComparer.Ordinal)
            .Select(g => (Owner: g.Key, Option: new IndividualOption("ref:" + coordinationReferences.Protect(actorId, g.Key),
                g.First().Coordination.Value ?? "No disponible")))
            .OrderBy(x => x.Option.Label, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Owner, StringComparer.Ordinal).ToArray();
        var ownerOptions = ownerEntries.Select(x => x.Option).ToArray();
        var selectedCoordination = selectedOwner is null ? "all" : ownerEntries.Single(x => x.Owner == selectedOwner).Option.Value;
        var periods = businesses.Values.Select(x => x.Profile.Period).Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
            .Select(x => new IndividualOption(x!, x!)).ToArray();
        var routes = businesses.Keys.Select(id => Summary(id).CurrentRoute)
            .Where(r => r is { Status: "available", VersionId: not null, VersionNumber: not null, Name: not null })
            .GroupBy(r => r!.VersionId!.Value).Select(g => new IndividualOption("ref:" + g.Key.ToString("D"),
                g.First()!.Name! + " · v" + g.First()!.VersionNumber)).OrderBy(x => x.Label, StringComparer.OrdinalIgnoreCase).ToArray();
        var resultsPartial = partial || routePartial || trackingPartial;
        partial = resultsPartial || routeOptionsPartial;
        return new(entries, page, request.PageSize, sorted.Length, totalPages, page != request.Page,
            new(periods, routes, ownerOptions), selectedCoordination,
            new(partial, cached.OldestAffectedAtUtc is not null, cached.OldestAffectedAtUtc,
                routePartial, trackingPartial, cached.Partial && request.Period is not null,
                cached.Partial && selectedOwner is not null, routeOptionsPartial, cached.Partial, cached.Partial, resultsPartial));
    }

    private static IndividualValue Present(string? value) => string.IsNullOrWhiteSpace(value)
        ? new("missing") : new("available", value);
}
