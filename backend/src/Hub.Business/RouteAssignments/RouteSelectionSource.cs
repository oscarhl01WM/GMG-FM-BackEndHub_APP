using Hub.Business.Authorization;
using Hub.Business.Students;
using Hub.Models.Students;

namespace Hub.Business.RouteAssignments;

public sealed record RouteSelectionCandidate(Guid StudentId, string Name, string? Email, string? Specialty, string? Coordination, string? CoordinationValue);
public sealed record RouteSelectionOption(string Value, string Name);
public sealed record RouteSelectionCandidatePage(IReadOnlyList<RouteSelectionCandidate> Items, int Page, int TotalPages,
    int Total, IReadOnlyList<string> Specialties, IReadOnlyList<RouteSelectionOption> Coordinations,
    StudentDataStatus? DataStatus = null);

/// <summary>Resuelve todos los resultados activos del directorio, no solo la página visible.</summary>
public sealed class RouteSelectionSource(IStudentDirectoryRepository students, StudentCacheService cache,
    BusinessAuthorizationService authorization) : IRouteSelectionSource
{
    public async Task<IReadOnlyList<Guid>> FindAllFilteredAsync(Guid actorId, RouteSelectionFilter filter, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var (records, _) = await ReadDirectoryAsync(actorId, token);
        return records.Where(x => Matches(filter, x)).Select(x => x.StudentId).OrderBy(x => x).ToArray();
    }

    public async Task<RouteSelectionCandidatePage> FindPageAsync(Guid actorId, RouteSelectionFilter filter, int page, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(filter);
        if (page < 1) throw new ArgumentOutOfRangeException(nameof(page));
        var (records, oldest) = await ReadDirectoryAsync(actorId, token);
        var matches = records.Where(x => Matches(filter, x)).OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.StudentId).ToArray();
        var offset = ((long)page - 1) * 20;
        var items = offset >= matches.Length ? [] : matches.Skip((int)offset).Take(20).ToArray();
        return new(items, page, (int)Math.Ceiling(matches.Length / 20d), matches.Length,
            Options(records.Select(x => x.Specialty)), CoordinationOptions(records), new(false, oldest is not null, oldest));
    }

    private async Task<(IReadOnlyList<RouteSelectionCandidate> Records, DateTimeOffset? Oldest)> ReadDirectoryAsync(Guid actorId, CancellationToken token)
    {
        await RequireReadAsync(actorId, token);
        var references = await students.ListAsync(token);
        if (references.Count == 0) return ([], null);
        var readable = new List<StudentReference>();
        foreach (var reference in references)
            if (await CanReadAsync(actorId, reference.Id, token)) readable.Add(reference);
        if (readable.Count == 0) return ([], null);
        var result = await cache.ReadAsync(readable.Select(x => x.Id).ToArray(), token, StudentCacheReadScope.ActiveDirectory);
        if (result.Pending || result.Partial || result.Unavailable ||
            readable.Any(x => !result.Profiles.TryGetValue(x.Id, out var profile) || !x.MatchesCache(profile)))
            throw new StudentCacheUnavailableException();
        var records = new List<RouteSelectionCandidate>();
        foreach (var item in readable)
        {
            var profile = result.Profiles[item.Id];
            if (profile.DealState != StudentCacheComponentState.Available || profile.State != "Activo") continue;
            StudentCrmOwnerCacheRecord? owner = null;
            if (!string.IsNullOrWhiteSpace(profile.CoordinatorId)) result.Owners.TryGetValue(profile.CoordinatorId, out owner);
            var fullName = string.Join(" ", new[] { profile.FirstName?.Trim(), profile.LastName?.Trim() }
                .Where(x => !string.IsNullOrWhiteSpace(x)));
            records.Add(new(item.Id, string.IsNullOrWhiteSpace(fullName) ? "Sin nombre" : fullName,
                profile.Email, First(profile.TechnicalSpecialty, profile.Specialty),
                owner?.State == StudentCacheComponentState.Available ? First(owner.Name, owner.Email) : null, profile.CoordinatorId));
        }
        return (records, result.OldestAffectedAtUtc);
    }

    public async Task<IReadOnlyList<Guid>> FindEligibleAsync(Guid actorId, IReadOnlyCollection<Guid> ids, CancellationToken token)
    {
        await RequireReadAsync(actorId, token);
        var references = new List<StudentReference>();
        foreach (var id in ids.Distinct())
        {
            if (!await CanReadAsync(actorId, id, token)) continue;
            var student = await students.FindAsync(id, token);
            if (student is not null) references.Add(student);
        }
        if (references.Count == 0) return [];
        var result = await cache.ReadAsync(references.Select(x => x.Id).ToArray(), token, StudentCacheReadScope.Authorization);
        if (result.Pending || result.Partial || result.Unavailable ||
            references.Any(x => !result.Profiles.TryGetValue(x.Id, out var profile) || !x.MatchesCache(profile)))
            throw new StudentCacheUnavailableException();
        return references.Where(x => result.Profiles[x.Id].DealState == StudentCacheComponentState.Available &&
            result.Profiles[x.Id].State == "Activo").Select(x => x.Id).ToArray();
    }

    private async Task RequireReadAsync(Guid actorId, CancellationToken token)
    {
        var decision = await authorization.AuthorizeAsync(new(actorId, ProtectedBusinessAction.Read,
            null, BusinessLifecycleState.Unknown, null, null, "Student"), token);
        if (!decision.Allowed) throw new UnauthorizedAccessException();
    }

    private async Task<bool> CanReadAsync(Guid actorId, Guid studentId, CancellationToken token) =>
        (await authorization.AuthorizeAsync(new(actorId, ProtectedBusinessAction.Read,
            studentId, BusinessLifecycleState.Unknown, null, null, "Student"), token)).Allowed;

    private static bool SearchMatches(string? search, params string?[] values) => string.IsNullOrWhiteSpace(search) ||
        values.Any(x => x?.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase) == true);
    private static bool EqualsFilter(string? filter, string? value) => string.IsNullOrWhiteSpace(filter) ||
        string.Equals(filter.Trim(), value?.Trim(), StringComparison.OrdinalIgnoreCase);
    private static string? First(params string?[] values) => values.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x))?.Trim();
    private static bool Matches(RouteSelectionFilter filter, RouteSelectionCandidate candidate) =>
        SearchMatches(filter.Search, candidate.Name, candidate.Email) && EqualsFilter(filter.Specialty, candidate.Specialty) &&
        (string.IsNullOrWhiteSpace(filter.Coordination) || string.Equals(filter.Coordination.Trim(), candidate.CoordinationValue, StringComparison.Ordinal));
    private static string[] Options(IEnumerable<string?> values) => values.Where(x => !string.IsNullOrWhiteSpace(x))
        .Select(x => x!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray();
    private static RouteSelectionOption[] CoordinationOptions(IEnumerable<RouteSelectionCandidate> records)
    {
        var options = records.Where(x => !string.IsNullOrWhiteSpace(x.CoordinationValue))
            .GroupBy(x => x.CoordinationValue!, StringComparer.Ordinal).Select(x => new RouteSelectionOption(x.Key,
                x.Select(y => y.Coordination).FirstOrDefault(y => !string.IsNullOrWhiteSpace(y)) ?? "Coordinación sin nombre"))
            .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Value, StringComparer.Ordinal).ToArray();
        var duplicates = options.GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase).Where(x => x.Count() > 1);
        var labels = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var group in duplicates)
        {
            var ordered = group.OrderBy(x => x.Value, StringComparer.Ordinal).ToArray();
            for (var i = 0; i < ordered.Length; i++) labels[ordered[i].Value] = $"{ordered[i].Name} — Opción {i + 1}";
        }
        return options.Select(x => x with { Name = labels.GetValueOrDefault(x.Value, x.Name) }).ToArray();
    }
}
