using Hub.Business.ActivityTracking;
using Hub.Business.Students;
using Hub.Business.Search;
using Hub.Models.Students;

namespace Hub.Business.Reports;

/// <summary>Autoriza cada negocio antes de leer la caché y las asignaciones de la consulta individual.</summary>
public sealed class StudentActivityResultsReportService(IStudentDirectoryRepository students, StudentCacheService cache,
    ReportAuthorization authorization, IIndividualAssignmentQuery assignments, IIndividualResultsSource results,
    ICoordinationReferenceService coordinationReferences, string? pipelineId)
{
    private static readonly HashSet<string> States = ["Activo", "Egresado", "Excluido", "Retiro voluntario"];
    private sealed record Business(StudentCrmCacheRecord Profile, IndividualValue Name, IndividualValue Identification,
        IndividualValue Coordination);

    public Task<StudentActivityResultsPage> ListAsync(Guid actorId, StudentActivityResultsRequest request,
        CancellationToken cancellationToken) => ListCoreAsync(actorId, request, false, null, cancellationToken);

    public Task<StudentActivityResultsPage> ListForExportAsync(Guid actorId, StudentActivityResultsRequest request,
        CancellationToken cancellationToken) => ListCoreAsync(actorId, request, true, null, cancellationToken);

    public Task<StudentActivityResultsPage> ListForExportAsync(Guid actorId, StudentActivityResultsRequest request,
        IReadOnlySet<Guid> authorizedBusinesses, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(authorizedBusinesses);
        return ListCoreAsync(actorId, request, true, authorizedBusinesses, cancellationToken);
    }

    private async Task<StudentActivityResultsPage> ListCoreAsync(Guid actorId, StudentActivityResultsRequest request,
        bool forExport, IReadOnlySet<Guid>? authorizedBusinesses, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Page < 1 || request.PageSize is not (10 or 25 or 50) ||
            request.BusinessState != "all" && !States.Contains(request.BusinessState) ||
            request.Period is not null && (string.IsNullOrWhiteSpace(request.Period) || request.Period.Length > 450) ||
            request.Activity is not null && request.Activity.Length > 450)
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
            if (!cached.Profiles.TryGetValue(reference.Id, out var profile)) continue;
            if (!reference.MatchesCache(profile)) { partial = true; continue; }
            if (profile.DealState == StudentCacheComponentState.Excluded)
            {
                // Una exclusión calculada para otro pipeline puede estar obsoleta.
                if (profile.Archived == false && string.Equals(profile.Pipeline, pipelineId, StringComparison.Ordinal)) partial = true;
                continue;
            }
            if (profile.DealState != StudentCacheComponentState.Available) continue;
            if (!States.Contains(profile.State ?? "") || profile.Archived != false ||
                !string.Equals(profile.Pipeline, pipelineId, StringComparison.Ordinal))
            { partial = true; continue; }
            var name = string.Join(" ", new[] { profile.FirstName?.Trim(), profile.LastName?.Trim() }.Where(x => !string.IsNullOrEmpty(x)));
            var coordination = string.IsNullOrWhiteSpace(profile.CoordinatorId) ? new IndividualValue("missing") :
                cached.Owners.TryGetValue(profile.CoordinatorId, out var owner) && owner.State == StudentCacheComponentState.Available
                    ? Present(owner.Name) : new IndividualValue("unavailable");
            businesses.Add(reference.Id, new(profile, Present(name), Present(profile.Identification), coordination));
        }
        if (partial && businesses.Count == 0 && readable.Length > 0) throw new StudentCacheUnavailableException();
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
        var rows = await assignments.ReadAsync(businesses.Keys.ToArray(), cancellationToken);
        if (rows.Any(x => !businesses.ContainsKey(x.StudentId)))
            throw new InvalidOperationException("La consulta devolvió una asignación fuera del alcance autorizado.");
        if (request.Period is not null && !businesses.Values.Any(x => string.Equals(x.Profile.Period, request.Period, StringComparison.Ordinal)))
        {
            if (partial) throw new StudentCacheUnavailableException();
            throw new ArgumentException("Período inválido.");
        }
        if (rows.Any(x => !x.Retired && RouteIsUnavailable(x))) partial = true;
        Guid? selectedRoute = null;
        if (request.Route is not null && request.Route != "none")
        {
            if (!request.Route.StartsWith("ref:", StringComparison.Ordinal) || !Guid.TryParse(request.Route[4..], out var parsed) || parsed == Guid.Empty)
                throw new ArgumentException("Ruta inválida.");
            if (!rows.Any(x => !x.Retired && !RouteIsUnavailable(x) && x.RouteVersionId == parsed))
            {
                if (partial) throw new StudentCacheUnavailableException();
                throw new TrackingReferenceStaleException("route_reference_stale");
            }
            selectedRoute = parsed;
        }
        var current = rows.Where(x => !x.Retired).ToArray();
        if (current.Select(x => x.AssignmentId).Distinct().Count() != current.Length)
            throw new InvalidOperationException("La consulta devolvió asignaciones duplicadas.");
        var matching = new List<TrackingAssignment>();
        foreach (var row in current)
        {
            var business = businesses[row.StudentId];
            if (request.BusinessState != "all" && business.Profile.State != request.BusinessState) continue;
            if (selectedOwner is not null && !string.Equals(business.Profile.CoordinatorId, selectedOwner, StringComparison.Ordinal)) continue;
            if (request.Period is not null && !string.Equals(business.Profile.Period, request.Period, StringComparison.Ordinal)) continue;
            if (!string.IsNullOrWhiteSpace(request.Activity) && !TextSearch.Contains(row.Activity, request.Activity)) continue;
            if (RouteIsUnavailable(row))
            {
                partial = true;
                if (request.Route is not null) continue;
            }
            if (request.Route == "none" && row.RouteVersionId is not null) continue;
            if (selectedRoute is not null && row.RouteVersionId != selectedRoute) continue;
            matching.Add(row);
        }
        var sorted = matching.OrderBy(x => businesses[x.StudentId].Name.Value, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Activity, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.AssignmentId).ToArray();
        var pages = (int)Math.Ceiling(sorted.Length / (double)request.PageSize);
        var page = Math.Min(request.Page, Math.Max(1, pages));
        var pageRows = forExport ? sorted : sorted.Skip((page - 1) * request.PageSize).Take(request.PageSize).ToArray();
        var authorizedAssignments = pageRows.Select(row => row.AssignmentId).ToHashSet();
        IReadOnlyDictionary<Guid, IndividualResult> values;
        try
        {
            var combined = new Dictionary<Guid, IndividualResult>();
            foreach (var batch in authorizedAssignments.Chunk(25))
            {
                var currentValues = await results.ReadAsync(batch, cancellationToken);
                if (currentValues.Keys.Any(id => !batch.Contains(id)))
                    throw new InvalidOperationException("La fuente devolvió un resultado fuera del alcance autorizado.");
                foreach (var (id, value) in currentValues) combined.Add(id, value);
            }
            values = combined;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception) when (!forExport && !cancellationToken.IsCancellationRequested)
        { values = new Dictionary<Guid, IndividualResult>(); partial = pageRows.Length > 0 || partial; }
        if (values.Keys.Any(id => !authorizedAssignments.Contains(id)))
            throw new InvalidOperationException("La fuente devolvió un resultado fuera del alcance autorizado.");
        var readableById = readable.ToDictionary(item => item.Id);
        var items = new List<StudentActivityResultsItem>(pageRows.Length);
        foreach (var row in pageRows)
        {
            var business = businesses[row.StudentId];
            if (!values.TryGetValue(row.AssignmentId, out var result)) { result = Unavailable(); partial = true; }
            var route = RouteIsUnavailable(row) ? new IndividualRouteValue("unavailable") : row.RouteVersionId is null
                ? new IndividualRouteValue("none") : row.RouteName is not null && row.RouteVersion is not null
                    ? new IndividualRouteValue("available", new(row.RouteName, row.RouteVersion.Value)) : new IndividualRouteValue("unavailable");
            items.Add(new(row.AssignmentId, business.Name, business.Identification, business.Profile.State!,
                Present(business.Profile.Period), business.Coordination, new(row.Activity, row.ActivityType), route,
                result.Criterion, result.Capture, result.ActivityCompletion, result.Result, result.Modules, result.Fields,
                Present(business.Profile.FirstName), Present(business.Profile.LastName), Present(business.Profile.Email), Present(business.Profile.Phone),
                Present(row.StudentId.ToString()), Present(readableById[row.StudentId].HubspotDealId), Present(readableById[row.StudentId].HubspotContactId),
                Present(readableById[row.StudentId].AssociationGeneration.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                Present(business.Profile.Pipeline), Present(business.Profile.TechnicalSpecialty), Present(business.Profile.Specialty),
                Present(business.Profile.Archived is null ? null : business.Profile.Archived.Value ? "Sí" : "No")));
        }
        var optionEntries = businesses.Values.Where(x => !string.IsNullOrWhiteSpace(x.Profile.CoordinatorId))
            .GroupBy(x => x.Profile.CoordinatorId!, StringComparer.Ordinal)
            .Select(g => (Owner: g.Key, Option: new IndividualOption("ref:" + coordinationReferences.Protect(actorId, g.Key),
                g.First().Coordination.Value ?? "No disponible")))
            .OrderBy(x => x.Option.Label, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Owner, StringComparer.Ordinal).ToArray();
        var options = optionEntries.Select(x => x.Option).ToArray();
        var selectedCoordination = selectedOwner is null ? "all" : optionEntries.Single(x => x.Owner == selectedOwner).Option.Value;
        var periods = businesses.Values.Select(x => x.Profile.Period).Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
            .Select(x => new IndividualOption(x!, x!)).ToArray();
        var routeOptions = current.Where(x => !RouteIsUnavailable(x) && x.RouteVersionId is not null && x.RouteName is not null && x.RouteVersion is not null)
            .GroupBy(x => x.RouteVersionId!.Value).Select(g => new IndividualOption("ref:" + g.Key.ToString("D"),
                g.First().RouteName! + " · v" + g.First().RouteVersion)).OrderBy(x => x.Label, StringComparer.OrdinalIgnoreCase).ToArray();
        return new(items, page, request.PageSize,
            sorted.Length, pages, page != request.Page, new(periods, routeOptions, options), selectedCoordination,
            new(partial, cached.OldestAffectedAtUtc is not null, cached.OldestAffectedAtUtc));
    }

    private static bool RouteIsUnavailable(TrackingAssignment row) => row.RouteUnavailable ||
        (row.RouteVersionId is not null && (row.RouteName is null || row.RouteVersion is null));

    private static IndividualValue Present(string? value) => string.IsNullOrWhiteSpace(value)
        ? new("missing") : new("available", value);
    private static IndividualResult Unavailable() => new(new("unavailable"), new("unavailable"), new("unavailable"),
        new("unavailable"), new("unavailable", []), new("unavailable", []));
}
