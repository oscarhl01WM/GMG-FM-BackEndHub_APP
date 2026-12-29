namespace Hub.Business.RouteAssignments;

public sealed record ManualCandidateQuery(Guid ActorId, Guid RouteAssignmentId, Guid UnitId,
    Guid? CandidateSetToken, int Page, int PageSize);
public sealed record ManualCandidateQueryResult(string Code, ManualCandidatePage? Page = null);

/// <summary>Consulta candidatas del negocio autorizado y revalida el conjunto en cada página.</summary>
public interface IManualRouteLinkCandidatesQuery
{
    Task<ManualCandidateQueryResult> FindAsync(ManualCandidateQuery request, CancellationToken cancellationToken);
}
