using System.Security.Cryptography;
using System.Text.Json;

namespace Hub.Business.DirectActivityAssignments;

/// <summary>Calcula revisiones transitorias sobre una base común de catálogo; no guarda recursos recuperables.</summary>
public sealed class DirectActivityAssignmentReviewService(IDirectActivityAssignmentCatalog catalog,
    IDirectActivityAssignmentStateReader states, DirectActivityAssignmentPlanner planner)
{
    public async Task<DirectReviewView> ReviewAsync(Guid actorId, DirectReviewInput input, CancellationToken token)
    {
        if (actorId == Guid.Empty) throw new DirectAssignmentException("session_invalid", DirectFailureScope.Session);
        if (input is null) throw new DirectAssignmentException("invalid_input");
        DirectAssignmentInput.RequireIds(input.StudentIds);
        DirectAssignmentInput.RequireIds(input.ActivityIds);
        var snapshot = await catalog.ReadAsync(token);
        var selected = Select(snapshot, input.ActivityIds);
        var businesses = new List<DirectBusinessReview>();
        DateTimeOffset? oldest = null;
        foreach (var id in input.StudentIds)
        {
            token.ThrowIfCancellationRequested();
            DirectStateRead read;
            try { read = await states.ReadAsync(actorId, id, token); }
            catch (DirectAssignmentException error) when (!error.OutcomeUnknown && error.Scope == DirectFailureScope.Business &&
                error.Code is "permission_denied" or "business_ineligible" or "business_changed" or "business_source_unavailable" or "not_found")
            {
                businesses.Add(new(id, null, false, error.Code, null, null, []));
                continue;
            }
            if (read.Code is not null || read.State is null)
            {
                businesses.Add(new(id, null, false, read.Code ?? "source_unavailable", null, null, []));
                continue;
            }
            if (read.State.StudentId != id) throw new DirectAssignmentException("source_unavailable", DirectFailureScope.Shared);
            var proposal = planner.Plan(read.State, selected);
            businesses.Add(new(id, read.DisplayName, true, null, Version(actorId, read.State, selected, proposal), read.State.CurrentRoute, proposal));
            var affected = read.CacheNotice?.OldestAffectedAtUtc;
            if (affected.HasValue && (!oldest.HasValue || affected < oldest)) oldest = affected;
        }
        var final = Select(await catalog.ReadAsync(token), input.ActivityIds);
        if (!selected.Select(x => x.CatalogVersion).SequenceEqual(final.Select(x => x.CatalogVersion)))
            throw new DirectAssignmentException("catalog_changed", DirectFailureScope.Catalog);
        return new(selected.Select((x, i) => new DirectReviewedActivity(x.Detail.Id, i + 1, x.Detail.Name, x.Detail.TypeName,
            x.PresentationLabel, x.CatalogVersion)).ToArray(), businesses, oldest is null ? null : new(true, oldest));
    }

    public static IReadOnlyList<DirectCatalogActivity> Select(DirectCatalogSnapshot snapshot, IReadOnlyList<Guid> ids)
    {
        var byId = snapshot.Activities.ToDictionary(x => x.Detail.Id);
        return ids.Select(id => byId.TryGetValue(id, out var activity) ? activity :
            throw new DirectAssignmentException("activity_hidden", DirectFailureScope.Catalog)).ToArray();
    }

    /// <summary>Huella de concurrencia, no una autorización ni una firma. Los resultados y notas no participan.</summary>
    public static string Version(Guid actorId, DirectAssignmentState state, IReadOnlyList<DirectCatalogActivity> selected,
        IReadOnlyList<DirectProposedActivity> proposal) => Convert.ToBase64String(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            actorId, state.StudentId, state.ContextRevision, state.CurrentRoute,
            activities = selected.Select(x => new { x.Detail.Id, x.CatalogVersion }),
            units = state.Units.OrderBy(x => x.UnitId), assignments = state.Assignments.OrderBy(x => x.AssignmentId),
            exclusions = state.Exclusions.OrderBy(x => x), proposal
        })));
}
