using Hub.Business.ActivityResults;
using Hub.Business.ActivityTracking;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hub.Repositories.ActivityTracking;

/// <summary>Lee resultados autorizados en lote mientras la guardia de SEG-01 permanece cerrada.</summary>
public sealed class SqlActivityTrackingResultsSource(HubDbContext db, ISyncCapabilityStateReader capability)
    : IActivityTrackingResultsSource
{
    public async Task<TrackingResults> ReadAsync(IReadOnlyList<Guid> authorizedAssignmentIds,
        IReadOnlyList<TrackingFieldKey> authorizedFieldKeys, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(authorizedAssignmentIds);
        ArgumentNullException.ThrowIfNull(authorizedFieldKeys);
        cancellationToken.ThrowIfCancellationRequested();
        var evaluations = new Dictionary<Guid, TrackingEvaluation>();
        // Los valores de campos especiales quedan fuera de la etapa actual.
        var fields = new Dictionary<TrackingFieldKey, TrackingValue>();
        var ids = authorizedAssignmentIds.Where(id => id != Guid.Empty).Distinct().ToArray();
        if (ids.Length == 0) return new(evaluations, fields);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // El mismo bloqueo que usa SEG-01 impide interpretar evidencia desconocida como ausencia.
        if (await capability.ReadLockedAsync(cancellationToken) != SyncCapabilityState.ClosedWithoutConfirmations)
            return new(evaluations, fields);

        var rows = await (from assignment in db.ActivityAssignments.AsNoTracking()
                          where ids.Contains(assignment.Id)
                          join result in db.ActivityResults.AsNoTracking() on assignment.Id equals result.AssignmentId into matching
                          from result in matching.DefaultIfEmpty()
                          select new { assignment.Id, assignment.CriterionSnapshot, assignment.TemplateSnapshot,
                              HasResult = result != null, Values = result == null ? null : result.Values })
            .ToArrayAsync(cancellationToken);
        foreach (var row in rows)
        {
            var projection = ActivityTrackingResultsProjection.Project(row.CriterionSnapshot, row.TemplateSnapshot, row.HasResult, row.Values);
            if (projection is null) continue;
            evaluations.Add(row.Id, projection.Evaluation);
        }
        await transaction.CommitAsync(cancellationToken);
        return new(evaluations, fields);
    }
}
