using Hub.Business.Authorization;
using Hub.Business.Students;
using Hub.Models.Enums;
using Hub.Models.Students;

namespace Hub.Business.ActivityTracking;

/// <summary>Construye la tabla desde negocios autorizados y la caché común de CRM.</summary>
public sealed class ActivityTrackingService(IStudentDirectoryRepository students, StudentCacheService cache,
    BusinessAuthorizationService authorization, BusinessBatchAuthorizationService batchAuthorization,
    IActivityTrackingQuery assignments, IActivityTrackingResultsSource results,
    ICoordinationReferenceService coordinationReferences)
{
    private const int PageSize = 20;
    private static readonly HashSet<string> AllowedStates = ["Activo", "Egresado", "Excluido", "Retiro voluntario"];
    private static readonly HashSet<string> AllowedActivityStates = ["pending", "in_progress", "approved", "failed"];
    private sealed record DirectoryEntry(Guid Id, string State, string? OwnerId, string? Name, string? Identification, string? Coordination);
    private sealed record Row(TrackingItem Item, string? OwnerId, Guid? RouteId, string BusinessState);

    public async Task<ActivityTrackingPage> ListAsync(Guid actorId, UserRole role, ActivityTrackingRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!AllowedStates.Contains(request.BusinessState) || request.Page < 1 ||
            (request.ActivityState is { Length: > 0 } state && !AllowedActivityStates.Contains(state)))
            throw new ArgumentException("Filtros inválidos.");
        var actorDecision = await authorization.AuthorizeAsync(new(actorId, ProtectedBusinessAction.Read, null,
            BusinessLifecycleState.Unknown, null, null, "Student"), cancellationToken);
        if (!actorDecision.Allowed || role is not (UserRole.SuperAdmin or UserRole.Coordination)) throw new UnauthorizedAccessException();
        var references = await students.ListAsync(cancellationToken);
        var decisions = await batchAuthorization.AuthorizeAsync(references.Select(reference =>
            new BusinessAuthorizationContext(actorId, ProtectedBusinessAction.Read, reference.Id,
                BusinessLifecycleState.Unknown, null, null, "Student")), cancellationToken);
        var permitted = decisions.Where(x => x.Decision.Allowed).Select(x => x.BusinessId).ToHashSet();
        var readable = references.Where(x => permitted.Contains(x.Id)).ToArray();
        var cached = await cache.ReadAsync(readable.Select(x => x.Id).ToArray(), cancellationToken, StudentCacheReadScope.Directory);
        if (cached.Pending) throw new StudentCachePendingException();
        if (cached.Unavailable) throw new StudentCacheUnavailableException();
        StudentCrmOwnerCacheRecord? own = null;
        DateTimeOffset? ownOldest = null;
        if (role == UserRole.Coordination)
        {
            var owner = await cache.ReadOwnerAsync(actorId, cancellationToken);
            if (owner.State == StudentCacheLoadState.Pending) throw new StudentCachePendingException();
            if (owner.State != StudentCacheLoadState.Available || owner.Owner is null) throw new StudentCacheUnavailableException();
            own = owner.Owner;
            ownOldest = owner.OldestAffectedAtUtc;
        }
        var partial = cached.Partial;
        var directory = new List<DirectoryEntry>();
        foreach (var reference in readable)
        {
            if (!cached.Profiles.TryGetValue(reference.Id, out var profile)) continue;
            if (!reference.MatchesCache(profile)) { partial = true; continue; }
            if (profile.DealState != StudentCacheComponentState.Available || !AllowedStates.Contains(profile.State ?? "")) continue;
            var ownerName = !string.IsNullOrWhiteSpace(profile.CoordinatorId) && cached.Owners.TryGetValue(profile.CoordinatorId, out var found)
                && found.State == StudentCacheComponentState.Available ? found.Name : null;
            var name = string.Join(" ", new[] { profile.FirstName?.Trim(), profile.LastName?.Trim() }.Where(x => !string.IsNullOrEmpty(x)));
            directory.Add(new(reference.Id, profile.State!, profile.CoordinatorId, string.IsNullOrEmpty(name) ? null : name,
                profile.Identification, string.IsNullOrWhiteSpace(ownerName) ? null : ownerName));
        }
        if (partial && directory.Count == 0 && readable.Length > 0) throw new StudentCacheUnavailableException();
        var owners = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in directory.Where(x => !string.IsNullOrWhiteSpace(x.OwnerId)))
            owners.TryAdd(item.OwnerId!, item.Coordination ?? "No disponible");
        if (own is not null)
        {
            if (!owners.ContainsKey(own.OwnerId) || !string.IsNullOrWhiteSpace(own.Name))
                owners[own.OwnerId] = string.IsNullOrWhiteSpace(own.Name) ? "No disponible" : own.Name;
        }
        string? selectedOwner;
        var selected = request.Coordination?.Trim();
        if (string.IsNullOrEmpty(selected)) selectedOwner = own?.OwnerId;
        else if (selected == "all") selectedOwner = null;
        else if (selected.StartsWith("ref:", StringComparison.Ordinal))
        {
            selectedOwner = coordinationReferences.Unprotect(actorId, selected[4..]);
            if (selectedOwner is null) throw new TrackingReferenceStaleException("coordination_reference_stale");
            if (!owners.ContainsKey(selectedOwner))
            {
                if (partial) throw new StudentCacheUnavailableException();
                throw new TrackingReferenceStaleException("coordination_reference_stale");
            }
        }
        else throw new ArgumentException("Coordinación inválida.");
        var optionEntries = owners.OrderBy(x => x.Value, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Key, StringComparer.Ordinal)
            .Select(x => (Owner: x.Key, Option: new CoordinationOption(coordinationReferences.Protect(actorId, x.Key), x.Value))).ToArray();
        var selectedCoordination = selectedOwner is null ? "all" : "ref:" + optionEntries.Single(x => x.Owner == selectedOwner).Option.Ref;
        var rows = await assignments.ReadAsync(directory.Select(x => x.Id).ToArray(), cancellationToken);
        var allowedIds = directory.Select(x => x.Id).ToHashSet();
        if (rows.Any(x => !allowedIds.Contains(x.StudentId))) throw new InvalidOperationException("Asignación fuera del conjunto autorizado.");
        var templates = rows.ToDictionary(x => x.AssignmentId, x => ActivityTrackingProjection.ReadTemplate(x.TemplateSnapshot));
        var fieldKeys = rows.SelectMany(x => templates[x.AssignmentId].Fields.Where(y => y.Id != Guid.Empty)
            .Select(y => new TrackingFieldKey(x.AssignmentId, y.Id))).ToArray();
        TrackingResults availableResults;
        try
        {
            availableResults = await results.ReadAsync(rows.Select(x => x.AssignmentId).ToArray(), fieldKeys, cancellationToken)
                ?? new TrackingResults(new Dictionary<Guid, TrackingEvaluation>(), new Dictionary<TrackingFieldKey, TrackingValue>());
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // La falla de la fuente de resultados no equivale a una ausencia confirmada.
            availableResults = new(new Dictionary<Guid, TrackingEvaluation>(), new Dictionary<TrackingFieldKey, TrackingValue>());
        }
        var directoryById = directory.ToDictionary(x => x.Id);
        var projected = rows.Select(row =>
        {
            var business = directoryById[row.StudentId];
            var evaluation = ActivityTrackingProjection.Evaluation(row.AssignmentId, availableResults);
            var route = row.RouteUnavailable ? new TrackingRoute("unavailable") : row.RouteVersionId is null
                ? new TrackingRoute("none") : new TrackingRoute("available", row.RouteName, row.RouteVersion);
            return new Row(new(row.AssignmentId, row.Retired, business.Name, business.Identification, business.Coordination,
                row.ActivityType, row.Activity, route, evaluation.ActivityState, evaluation.Result,
                ActivityTrackingProjection.Fields(row.AssignmentId, templates[row.AssignmentId], availableResults)),
                business.OwnerId, row.RouteVersionId, business.State);
        }).ToArray();
        var routeOptions = rows.Where(x => x.RouteVersionId is not null && x.RouteName is not null && x.RouteVersion is not null)
            .GroupBy(x => x.RouteVersionId!.Value).Select(g => new RouteOption(g.Key, g.First().RouteName!, g.First().RouteVersion!.Value))
            .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Version).ThenBy(x => x.Ref).ToArray();
        Guid? routeId = null;
        if (!string.IsNullOrEmpty(request.Route) && request.Route != "none")
        {
            if (!request.Route.StartsWith("ref:", StringComparison.Ordinal) || !Guid.TryParse(request.Route[4..], out var parsed))
                throw new ArgumentException("Ruta inválida.");
            if (!routeOptions.Any(x => x.Ref == parsed))
            {
                if (partial) throw new StudentCacheUnavailableException();
                throw new TrackingReferenceStaleException("route_reference_stale");
            }
            routeId = parsed;
        }
        bool Has(string? source, string? filter) => string.IsNullOrWhiteSpace(filter) ||
            (source?.Contains(filter.Trim(), StringComparison.OrdinalIgnoreCase) ?? false);
        var matching = projected.Where(row =>
        {
            var item = row.Item;
            if (row.BusinessState != request.BusinessState || (!request.IncludeRetired && item.Retired)) return false;
            if (selectedOwner is not null && !string.Equals(row.OwnerId, selectedOwner, StringComparison.Ordinal)) return false;
            if (request.Route == "none" && item.Route.State != "none" || routeId is not null && row.RouteId != routeId) return false;
            if (!string.IsNullOrEmpty(request.ActivityState) && (item.ActivityState.State != "available" || item.ActivityState.Value != request.ActivityState)) return false;
            if (!Has(item.Student, request.Student) || !Has(item.Identification, request.Identification)) return false;
            if (!string.IsNullOrWhiteSpace(request.Activity) && !Has(item.ActivityType, request.Activity) && !Has(item.Activity, request.Activity)) return false;
            if (!string.IsNullOrWhiteSpace(request.Result) && (item.Result.State == "unavailable" || !Has(item.Result.State == "missing" ? "-" : item.Result.Display, request.Result))) return false;
            if (!string.IsNullOrWhiteSpace(request.SpecialFields))
            {
                var text = item.SpecialFields.State == "unavailable" ? "No disponible" : string.Join(" ", item.SpecialFields.Items.Select(x =>
                    $"{x.Name}: {(x.State == "missing" ? "-" : x.State == "unavailable" ? "No disponible" : x.Display)}"));
                if (!Has(text, request.SpecialFields)) return false;
            }
            return true;
        }).OrderBy(x => x.Item.Student, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Item.Activity, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Item.AssignmentId).Select(x => x.Item).ToArray();
        var pages = (int)Math.Ceiling(matching.Length / (double)PageSize);
        var effectivePage = Math.Min(request.Page, Math.Max(1, pages));
        var pageItems = matching.Skip((effectivePage - 1) * PageSize).Take(PageSize).ToArray();
        var oldest = cached.OldestAffectedAtUtc is null ? ownOldest : ownOldest is null ? cached.OldestAffectedAtUtc :
            cached.OldestAffectedAtUtc < ownOldest ? cached.OldestAffectedAtUtc : ownOldest;
        return new(pageItems, effectivePage, PageSize, matching.Length, pages, effectivePage != request.Page,
            optionEntries.Select(x => x.Option).ToArray(), selectedCoordination, routeOptions,
            new(partial, oldest is not null, oldest));
    }

}
