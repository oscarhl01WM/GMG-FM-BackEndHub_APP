using Hub.Business.Authorization;
using Hub.Business.Search;
using Hub.Business.RouteAssignments;
using Hub.Models.Enums;
using Hub.Models.Students;

namespace Hub.Business.Students;

public sealed class StudentCachePendingException : Exception;
public sealed class StudentCacheUnavailableException : Exception;

/// <summary>Directorio de estudiantes basado en proyecciones CRM de identidades autorizadas.</summary>
public sealed class CachedStudentDirectoryService(
    IStudentDirectoryRepository students, StudentCacheService cache,
    BusinessAuthorizationService authorization, BusinessBatchAuthorizationService batchAuthorization, TimeProvider clock,
    IRouteProgressSource? progressSource = null) : IStudentDirectoryService
{
    private const int PageSize = 20;
    private static readonly HashSet<string> AllowedStates = new(StringComparer.Ordinal)
        { "Activo", "Egresado", "Excluido", "Retiro voluntario" };
    private static readonly HashSet<string> TrackingCodes = new(StringComparer.OrdinalIgnoreCase)
        { "green", "yellow", "orange", "red", "no_results", "insufficient_results", "no_route" };
    private static readonly IReadOnlyDictionary<string, Func<StudentDirectoryItem, string?>> Columns =
        new Dictionary<string, Func<StudentDirectoryItem, string?>>(StringComparer.OrdinalIgnoreCase)
        {
            ["name"] = item => item.Name,
            ["identification"] = item => item.Identification,
            ["specialty"] = item => item.Specialty
        };

    public async Task<StudentDirectoryPage> ListAsync(Guid actorId, UserRole role, string state, int page,
        IReadOnlyDictionary<string, string>? filters, string? coordination, string? authenticatedEmail, CancellationToken cancellationToken)
        => await ListAsync(actorId, role, state, page, filters, coordination, authenticatedEmail, null, cancellationToken);

    /// <summary>Aplica los filtros de indicadores al conjunto autorizado antes de paginar.</summary>
    public async Task<StudentDirectoryPage> ListAsync(Guid actorId, UserRole role, string state, int page,
        IReadOnlyDictionary<string, string>? filters, string? coordination, string? authenticatedEmail,
        StudentProgressRange? progressRange, CancellationToken cancellationToken)
    {
        if (!AllowedStates.Contains(state)) throw new ArgumentException("Estado inválido.", nameof(state));
        if (page < 1) throw new ArgumentOutOfRangeException(nameof(page));
        if (progressRange is not null && (progressRange.Minimum is < 0 or > 100 || progressRange.Maximum is < 0 or > 100 ||
            (progressRange.Minimum.HasValue && progressRange.Maximum.HasValue && progressRange.Minimum > progressRange.Maximum) ||
            (progressRange.Minimum.HasValue && decimal.Round(progressRange.Minimum.Value, 2) != progressRange.Minimum.Value) ||
            (progressRange.Maximum.HasValue && decimal.Round(progressRange.Maximum.Value, 2) != progressRange.Maximum.Value)))
            throw new ArgumentException("Intervalo de avance inválido.", nameof(progressRange));
        var normalized = NormalizeFilters(filters);
        normalized.Remove("trackingStatus", out var trackingFilter);
        normalized.Remove("route", out var routeFilter);
        Guid? routeVersionFilter = null;
        var withoutRoute = string.Equals(routeFilter, "none", StringComparison.OrdinalIgnoreCase);
        if (routeFilter is not null && !withoutRoute)
        {
            if (!routeFilter.StartsWith("ref:", StringComparison.OrdinalIgnoreCase) ||
                !Guid.TryParse(routeFilter[4..], out var parsedVersion) || parsedVersion == Guid.Empty)
                throw new ArgumentException("Filtro de ruta inválido.", nameof(filters));
            routeVersionFilter = parsedVersion;
        }
        var references = await students.ListAsync(cancellationToken);
        var decisions = await batchAuthorization.AuthorizeAsync(references.Select(reference =>
            new BusinessAuthorizationContext(actorId, ProtectedBusinessAction.Read, reference.Id,
                BusinessLifecycleState.Unknown, null, null, "Student")), cancellationToken);
        var permitted = decisions.Where(result => result.Decision.Allowed).Select(result => result.BusinessId).ToHashSet();
        var readable = references.Where(reference => permitted.Contains(reference.Id)).ToArray();
        if (readable.Length == 0 && references.Count > 0)
            return new([], page, 0, 0, [], null, new(false, false, null));
        if (references.Count == 0)
        {
            var decision = await authorization.AuthorizeAsync(new BusinessAuthorizationContext(actorId,
                ProtectedBusinessAction.Read, null, BusinessLifecycleState.Unknown, null, null, "Student"), cancellationToken);
            if (!decision.Allowed) return new([], page, 0, 0, [], null, new(false, false, null));
        }

        var result = await cache.ReadAsync(readable.Select(reference => reference.Id).ToArray(), cancellationToken, StudentCacheReadScope.Directory);
        if (result.Pending) throw new StudentCachePendingException();
        if (result.Unavailable) throw new StudentCacheUnavailableException();

        StudentCrmOwnerCacheRecord? sessionOwner = null;
        DateTimeOffset? ownerOutdated = null;
        if (role == UserRole.Coordination)
        {
            if (string.IsNullOrWhiteSpace(authenticatedEmail)) throw new StudentCacheUnavailableException();
            var ownerResult = await cache.ReadOwnerAsync(actorId, cancellationToken);
            if (ownerResult.State == StudentCacheLoadState.Pending) throw new StudentCachePendingException();
            if (ownerResult.State != StudentCacheLoadState.Available || ownerResult.Owner is null)
                throw new StudentCacheUnavailableException();
            sessionOwner = ownerResult.Owner;
            ownerOutdated = ownerResult.OldestAffectedAtUtc;
        }

        var directory = readable.Where(reference => result.Profiles.TryGetValue(reference.Id, out var profile) &&
                profile.DealState == StudentCacheComponentState.Available && AllowedStates.Contains(profile.State ?? ""))
            .Select(reference => BuildEntry(reference.Id, result.Profiles[reference.Id], result.Owners)).ToArray();
        var options = directory.Select(entry => entry.CoordinationLabel).Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(value => value, StringComparer.OrdinalIgnoreCase).ToList();
        var requested = string.IsNullOrWhiteSpace(coordination) ? null : coordination.Trim();
        var selected = requested ?? (sessionOwner is null ? null : DisplayOwner(sessionOwner));
        if (selected is not null && !options.Contains(selected, StringComparer.OrdinalIgnoreCase))
        {
            options.Add(selected);
            options.Sort(StringComparer.OrdinalIgnoreCase);
        }
        IEnumerable<Entry> matching = directory.Where(entry => string.Equals(entry.State, state, StringComparison.Ordinal));
        if (role == UserRole.Coordination && sessionOwner is not null && requested is null)
            matching = matching.Where(entry => string.Equals(entry.CoordinatorId, sessionOwner.OwnerId, StringComparison.Ordinal));
        else if (requested is not null)
            matching = matching.Where(entry => string.Equals(entry.CoordinationLabel, requested, StringComparison.OrdinalIgnoreCase));
        if (normalized.Count > 0)
            matching = matching.Where(entry => normalized.All(filter => TextSearch.Contains(Columns[filter.Key](entry.Item), filter.Value)));
        var candidates = matching.Select(entry => entry.Item).ToArray();
        var summaries = progressSource is null || candidates.Length == 0
            ? new Dictionary<Guid, RouteProgressSummary>()
            : await progressSource.ReadAsync(actorId, candidates.Select(item => item.Id).ToArray(), cancellationToken);
        var progressPartial = false;
        var trackingPartial = false;
        var routePartial = false;
        var routeOptionsPartial = false;
        var routeOptions = new Dictionary<Guid, StudentRouteOption>();
        var selectedItems = new List<StudentDirectoryItem>();
        foreach (var item in candidates)
        {
            var summary = summaries.GetValueOrDefault(item.Id) ??
                new RouteProgressSummary(new("unavailable", null, null, null), "unavailable");
            var currentRoute = summary.CurrentRoute ?? new CurrentRouteValue("unavailable", null);
            if (currentRoute.Status == "available" && currentRoute.VersionId is Guid versionId && versionId != Guid.Empty &&
                currentRoute.VersionNumber is > 0 && !string.IsNullOrWhiteSpace(currentRoute.Name))
                routeOptions.TryAdd(versionId, new(versionId, currentRoute.Name.Trim(), currentRoute.VersionNumber.Value));
            else if (currentRoute.Status != "no_route") routeOptionsPartial = true;
            bool? progressMatch = progressRange is null ? true :
                RouteProgressCalculator.MatchesProgress(summary.RouteProgress, progressRange.Minimum, progressRange.Maximum);
            var label = TrackingLabel(summary.TrackingStatus);
            bool? trackingMatch = trackingFilter is null ? true : label is null ? null :
                TrackingCodes.Contains(trackingFilter)
                    ? string.Equals(summary.TrackingStatus, trackingFilter, StringComparison.OrdinalIgnoreCase)
                    : TextSearch.Contains(label, trackingFilter) ||
                        TextSearch.Contains(LegacyTrackingLabel(summary.TrackingStatus), trackingFilter) ||
                        TextSearch.Contains(PreviousTrackingLabel(summary.TrackingStatus), trackingFilter);
            bool? routeMatch = routeFilter is null ? true : currentRoute.Status switch
            {
                "no_route" => withoutRoute,
                "available" when withoutRoute => false,
                "available" when currentRoute.VersionId is Guid id && id != Guid.Empty => id == routeVersionFilter,
                _ => null
            };
            if (progressMatch == false || trackingMatch == false || routeMatch == false) continue;
            if (progressMatch is null || trackingMatch is null || routeMatch is null)
            {
                progressPartial |= progressMatch is null;
                trackingPartial |= trackingMatch is null;
                routePartial |= routeMatch is null;
                continue;
            }
            selectedItems.Add(item with { RouteProgress = summary.RouteProgress, TrackingStatus = summary.TrackingStatus,
                CurrentRoute = currentRoute });
        }
        var filtered = selectedItems.ToArray();
        var totalPages = (int)Math.Ceiling((double)filtered.Length / PageSize);
        var offset = (long)(page - 1) * PageSize;
        var items = offset >= filtered.Length ? [] : filtered.Skip((int)offset).Take(PageSize).ToArray();
        var oldest = Earliest(OldestUsedByDirectory(result), ownerOutdated);
        return new(items, page, totalPages, filtered.Length, options, selected,
            new(result.Partial || progressPartial || trackingPartial || routePartial, oldest is not null, oldest,
                progressPartial, trackingPartial, routePartial, routeOptionsPartial),
            routeOptions.Values.OrderBy(option => option.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(option => option.Version).ToArray());
    }

    public async Task<StudentProfileItem?> GetAsync(Guid actorId, Guid studentId, CancellationToken cancellationToken)
    {
        var decision = await authorization.AuthorizeAsync(new BusinessAuthorizationContext(actorId,
            ProtectedBusinessAction.Read, studentId, BusinessLifecycleState.Unknown, null, null, "Student"), cancellationToken);
        if (!decision.Allowed) throw new UnauthorizedAccessException();
        var reference = await students.FindAsync(studentId, cancellationToken);
        if (reference is null) return null;
        var result = await cache.ReadAsync([studentId], cancellationToken);
        if (result.Pending || result.Unavailable || !result.Profiles.TryGetValue(studentId, out var profile))
            throw new StudentCacheUnavailableException();
        if (profile.DealState == StudentCacheComponentState.Excluded || profile.State is null) return null;
        var entry = BuildEntry(studentId, profile, result.Owners);
        var oldest = OldestUsedByProfile(profile, result.Owners);
        return new(studentId, entry.Item.Name, entry.Item.Identification, entry.Item.Specialty, entry.Item.Coordination,
            profile.Email, profile.Phone, new(oldest is not null, oldest));
    }

    private static Entry BuildEntry(Guid id, StudentCrmCacheRecord profile,
        IReadOnlyDictionary<string, StudentCrmOwnerCacheRecord> owners)
    {
        StudentCrmOwnerCacheRecord? owner = null;
        if (!string.IsNullOrWhiteSpace(profile.CoordinatorId)) owners.TryGetValue(profile.CoordinatorId, out owner);
        var coordination = owner is { State: StudentCacheComponentState.Available } ? FirstAvailable(owner.Name, owner.Email) : null;
        var name = string.Join(" ", new[] { profile.FirstName?.Trim(), profile.LastName?.Trim() }.Where(value => !string.IsNullOrWhiteSpace(value)));
        var specialty = FirstAvailable(profile.TechnicalSpecialty, profile.Specialty);
        var item = new StudentDirectoryItem(id, string.IsNullOrEmpty(name) ? null : name, profile.Identification, specialty, coordination);
        return new(profile.State!, profile.CoordinatorId, coordination ?? "No disponible", item);
    }

    private static Dictionary<string, string> NormalizeFilters(IReadOnlyDictionary<string, string>? filters)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (filters is null) return result;
        foreach (var (column, value) in filters)
        {
            if (!Columns.ContainsKey(column) && !string.Equals(column, "trackingStatus", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(column, "route", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Filtro de columna inválido.", nameof(filters));
            var query = value.Trim();
            if (query.Length > 0) result[column] = query;
        }
        return result;
    }

    private static string? TrackingLabel(string status) => status switch
    {
        "green" => "Adecuado", "yellow" => "Atención", "orange" => "Prioridad alta", "red" => "Crítico",
        "no_results" => "Sin resultados", "insufficient_results" => "Sin resultados suficientes", "no_route" => "Sin ruta",
        _ => null
    };

    private static string? LegacyTrackingLabel(string status) => status switch
    {
        "green" => "Verde", "yellow" => "Amarillo", "orange" => "Naranja", "red" => "Rojo", _ => null
    };

    private static string? PreviousTrackingLabel(string status) => status switch
    {
        "green" => "Hasta 10 % reprobadas", "yellow" => "Más de 10 % y hasta 30 % reprobadas",
        "orange" => "Más de 30 % y hasta 60 % reprobadas", "red" => "Más de 60 % reprobadas", _ => null
    };

    private static string DisplayOwner(StudentCrmOwnerCacheRecord owner) => FirstAvailable(owner.Name, owner.Email) ?? "No disponible";
    private DateTimeOffset? OldestUsedByDirectory(StudentCacheReadResult result)
    {
        var data = new List<StudentCacheDatum>();
        foreach (var profile in result.Profiles.Values)
        {
            data.Add(new(profile.DealFetchedAtUtc, profile.DealLastFailureAtUtc, profile.DealFailureCategory));
            if (profile.DealState == StudentCacheComponentState.Available && AllowedStates.Contains(profile.State ?? ""))
                AddContactAndOwner(data, profile, result.Owners);
        }
        return StudentCacheFreshness.OldestAffected(data, clock.GetUtcNow());
    }

    private DateTimeOffset? OldestUsedByProfile(StudentCrmCacheRecord profile, IReadOnlyDictionary<string, StudentCrmOwnerCacheRecord> owners)
    {
        var data = new List<StudentCacheDatum> { new(profile.DealFetchedAtUtc, profile.DealLastFailureAtUtc, profile.DealFailureCategory) };
        AddContactAndOwner(data, profile, owners);
        return StudentCacheFreshness.OldestAffected(data, clock.GetUtcNow());
    }

    private static void AddContactAndOwner(List<StudentCacheDatum> data, StudentCrmCacheRecord profile,
        IReadOnlyDictionary<string, StudentCrmOwnerCacheRecord> owners)
    {
        data.Add(new(profile.ContactFetchedAtUtc, profile.ContactLastFailureAtUtc, profile.ContactFailureCategory));
        if (!string.IsNullOrWhiteSpace(profile.CoordinatorId) && owners.TryGetValue(profile.CoordinatorId, out var owner))
            data.Add(new(owner.FetchedAtUtc, owner.LastFailureAtUtc, owner.FailureCategory));
    }
    private static string? FirstAvailable(params string?[] values) => values.Select(value => value?.Trim()).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
    private static DateTimeOffset? Earliest(DateTimeOffset? first, DateTimeOffset? second) => first is null ? second : second is null ? first : first < second ? first : second;
    private sealed record Entry(string State, string? CoordinatorId, string CoordinationLabel, StudentDirectoryItem Item);
}
