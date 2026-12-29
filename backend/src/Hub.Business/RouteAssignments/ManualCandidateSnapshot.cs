namespace Hub.Business.RouteAssignments;

public sealed record ManualCandidatePage(Guid CandidateSetToken, string RouteAssignmentVersion,
    IReadOnlyList<ManualRouteCandidateView> Items, int? NextPage)
{
    public IReadOnlyList<ManualNewCandidateView> NewActivities { get; init; } = [];
}

/// <summary>Conjunto autorizado fijado antes de paginar; no implementa almacenamiento ni retención.</summary>
public sealed class ManualCandidateSnapshot
{
    private readonly IReadOnlyList<ManualRouteCandidateView> items;
    private readonly IReadOnlyList<ManualNewCandidateView> newActivities;
    private readonly Guid actorId;
    private readonly Guid routeAssignmentId;
    private readonly Guid unitId;
    private readonly string routeRevision;
    private readonly string candidateRevision;

    public ManualCandidateSnapshot(Guid token, Guid actorId, Guid routeAssignmentId, Guid unitId,
        string routeRevision, string candidateRevision, IReadOnlyList<ManualRouteCandidateView> items,
        IReadOnlyList<ManualNewCandidateView>? newActivities = null)
    {
        if (token == Guid.Empty || actorId == Guid.Empty || routeAssignmentId == Guid.Empty || unitId == Guid.Empty ||
            string.IsNullOrWhiteSpace(routeRevision) || string.IsNullOrWhiteSpace(candidateRevision) || items is null ||
            items.Any(x => x is null || x.ActivityAssignmentId == Guid.Empty) ||
            items.Select(x => x.ActivityAssignmentId).Distinct().Count() != items.Count ||
            (newActivities is not null && (newActivities.Any(x => x is null || x.ActivityId == Guid.Empty) ||
                newActivities.Select(x => x.ActivityId).Distinct().Count() != newActivities.Count)))
            throw new ManualRouteCandidateException("invalid_input");
        Token = token; this.actorId = actorId; this.routeAssignmentId = routeAssignmentId; this.unitId = unitId;
        this.routeRevision = routeRevision; this.candidateRevision = candidateRevision;
        this.items = Array.AsReadOnly(items.ToArray());
        this.newActivities = Array.AsReadOnly((newActivities ?? []).ToArray());
    }

    public Guid Token { get; }

    /// <summary>Revalida permiso, alcance y revisiones antes de devolver cualquier página.</summary>
    public ManualCandidatePage GetPage(Guid actorId, bool? authorized, Guid token, Guid routeAssignmentId, Guid unitId,
        string routeRevision, string candidateRevision, int page, int pageSize)
    {
        if (actorId != this.actorId || authorized == false) throw new ManualRouteCandidateException("permission_denied");
        if (authorized is null) throw new ManualRouteCandidateException("authorization_unavailable");
        if (token != Token || routeAssignmentId != this.routeAssignmentId || unitId != this.unitId)
            throw new ManualRouteCandidateException("candidate_set_unavailable");
        if (!string.Equals(routeRevision, this.routeRevision, StringComparison.Ordinal) ||
            !string.Equals(candidateRevision, this.candidateRevision, StringComparison.Ordinal))
            throw new ManualRouteCandidateException("candidate_set_changed");
        if (page < 1 || pageSize < 1) throw new ManualRouteCandidateException("invalid_input");
        var offset = ((long)page - 1) * pageSize;
        var total = Math.Max(items.Count, newActivities.Count);
        if (offset >= total) return new(Token, this.routeRevision, Array.Empty<ManualRouteCandidateView>(), null);
        var values = items.Skip((int)offset).Take(pageSize).ToArray();
        var newValues = newActivities.Skip((int)offset).Take(pageSize).ToArray();
        int? next = offset + pageSize < total ? page + 1 : null;
        return new(Token, this.routeRevision, Array.AsReadOnly(values), next) { NewActivities = Array.AsReadOnly(newValues) };
    }
}
