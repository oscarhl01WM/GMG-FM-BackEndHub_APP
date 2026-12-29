using Hub.Models.RouteAssignments;

namespace Hub.Business.RouteAssignments;

public sealed record NewActivityAssignment(ActivityAssignment Assignment, Guid TypeId);

/// <summary>Datos ya autorizados y revalidados para preparar la escritura de un negocio.</summary>
public sealed record RouteAssignmentWriteSet(
    RouteAssignment Route,
    string ExpectedRouteRevision,
    Guid? PreviousRouteAssignmentId,
    IReadOnlyCollection<NewActivityAssignment> NewActivities,
    IReadOnlyCollection<RouteUnitLink> Links,
    IReadOnlyCollection<RouteActivityExclusion> Exclusions,
    IReadOnlyDictionary<Guid, string> ExpectedCatalogRevisions);

/// <summary>Prepara una mutación dentro de la transacción suministrada por el llamador.</summary>
/// <remarks>El llamador debe autorizar y registrar auditoría; la escritura revalida y protege catálogo y versión hasta el commit o rollback.</remarks>
public interface IRouteAssignmentRepository
{
    Task StageAsync(RouteAssignmentWriteSet writeSet, CancellationToken cancellationToken);
}
