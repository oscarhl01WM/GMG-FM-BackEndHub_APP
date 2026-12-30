using Hub.Business.ActivityTracking;
using Hub.Business.Reports;

namespace Hub.Repositories.Reports;

/// <summary>Reutiliza la lectura de rutas vigentes sin incluir asignaciones retiradas.</summary>
public sealed class StudentActivityResultsReportQuery(IActivityTrackingQuery tracking) : IIndividualAssignmentQuery
{
    public async Task<IReadOnlyList<TrackingAssignment>> ReadAsync(IReadOnlyList<Guid> authorizedBusinessIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(authorizedBusinessIds);
        var allowed = authorizedBusinessIds.ToHashSet();
        var rows = await tracking.ReadAsync(authorizedBusinessIds, cancellationToken);
        if (rows.Any(row => !allowed.Contains(row.StudentId)))
            throw new InvalidOperationException("La fuente devolvió un negocio no autorizado.");
        return rows.Where(row => !row.Retired).ToArray();
    }
}
