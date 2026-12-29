using Hub.Business.Authorization;
using Hub.Business.Students;

namespace Hub.Business.RouteAssignments;

public sealed record RouteSelectionCandidate(Guid StudentId, string Name, string? Email, string? Specialty, string? Coordination, string? CoordinationValue);
public sealed record RouteSelectionOption(string Value, string Name);
public sealed record RouteSelectionCandidatePage(IReadOnlyList<RouteSelectionCandidate> Items, int Page, int TotalPages,
    int Total, IReadOnlyList<string> Specialties, IReadOnlyList<RouteSelectionOption> Coordinations);

/// <summary>Resuelve todos los resultados activos del directorio, no solo la página visible.</summary>
public sealed class RouteSelectionSource(IStudentDirectoryRepository students, IStudentStateReader states,
    IStudentProfileReader profiles, BusinessAuthorizationService authorization) : IRouteSelectionSource
{
    public async Task<IReadOnlyList<Guid>> FindAllFilteredAsync(Guid actorId, RouteSelectionFilter filter, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var records = await ReadDirectoryAsync(actorId, token);
        return records.Where(x => Matches(filter, x)).Select(x => x.StudentId).OrderBy(x => x).ToArray();
    }

    public async Task<RouteSelectionCandidatePage> FindPageAsync(Guid actorId, RouteSelectionFilter filter, int page, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(filter);
        if (page < 1) throw new ArgumentOutOfRangeException(nameof(page));
        var records = await ReadDirectoryAsync(actorId, token);
        var matches = records.Where(x => Matches(filter, x)).OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.StudentId).ToArray();
        var offset = ((long)page - 1) * 20;
        var items = offset >= matches.Length ? [] : matches.Skip((int)offset).Take(20).ToArray();
        return new(items, page, (int)Math.Ceiling(matches.Length / 20d), matches.Length,
            Options(records.Select(x => x.Specialty)), CoordinationOptions(records));
    }

    private async Task<IReadOnlyList<RouteSelectionCandidate>> ReadDirectoryAsync(Guid actorId, CancellationToken token)
    {
        await RequireReadAsync(actorId, token);
        var references = await students.ListAsync(token);
        if (references.Count == 0) return [];
        var readable = new List<StudentReference>();
        foreach (var reference in references)
            if (await CanReadAsync(actorId, reference.Id, token)) readable.Add(reference);
        if (readable.Count == 0) return [];
        var current = await states.ReadStatesAsync(readable.Select(x => x.HubspotDealId).ToArray(), token);
        if (readable.Any(x => !current.ContainsKey(x.HubspotDealId))) throw new InvalidOperationException("Estado no disponible.");
        var active = readable.Where(x => current[x.HubspotDealId] == "Activo").ToArray();
        var records = new RouteSelectionCandidate[active.Length];
        await Parallel.ForEachAsync(Enumerable.Range(0, active.Length),
            new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = token }, async (index, ct) =>
            {
                var item = active[index];
                var profile = await profiles.ReadSelectionAsync(item.HubspotDealId, item.HubspotContactId, ct);
                var fullName = string.Join(" ", new[] { profile.FirstName?.Trim(), profile.LastName?.Trim() }
                    .Where(x => !string.IsNullOrWhiteSpace(x)));
                records[index] = new(item.Id, string.IsNullOrWhiteSpace(fullName) ? "Sin nombre" : fullName,
                    profile.Email, profile.Specialty, First(profile.CoordinatorName, profile.CoordinatorEmail), profile.CoordinatorId);
            });
        return records;
    }

    public async Task<IReadOnlyList<Guid>> FindEligibleAsync(Guid actorId, IReadOnlyCollection<Guid> ids, CancellationToken token)
    {
        await RequireReadAsync(actorId, token);
        var result = new List<Guid>();
        foreach (var id in ids.Distinct())
        {
            if (!await CanReadAsync(actorId, id, token)) continue;
            var student = await students.FindAsync(id, token);
            if (student is not null && await states.ReadStateAsync(student.HubspotDealId, token) == "Activo") result.Add(id);
        }
        return result;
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
