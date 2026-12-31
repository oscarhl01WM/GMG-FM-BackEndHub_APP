using Hub.Business.ActivityResults;
using Hub.Business.ActivityTracking;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hub.Repositories.ActivityTracking;

/// <summary>Lee resultados autorizados y comprueba la evidencia de sincronización disponible.</summary>
public sealed class SqlActivityTrackingResultsSource(HubDbContext db, ISyncCapabilityStateReader capability,
    ISyncEvidenceReader evidenceReader)
    : IActivityTrackingResultsSource
{
    public async Task<TrackingResults> ReadAsync(IReadOnlyList<Guid> authorizedAssignmentIds,
        IReadOnlyList<TrackingFieldKey> authorizedFieldKeys, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(authorizedAssignmentIds);
        ArgumentNullException.ThrowIfNull(authorizedFieldKeys);
        cancellationToken.ThrowIfCancellationRequested();
        if (!authorizedAssignmentIds.Any(id => id != Guid.Empty)) return new(new Dictionary<Guid, TrackingEvaluation>(), new Dictionary<TrackingFieldKey, TrackingValue>());
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var result = await ReadWithinTransactionAsync(authorizedAssignmentIds, authorizedFieldKeys, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    /// <summary>Reutiliza una transacción que ya autorizó las asignaciones indicadas.</summary>
    public async Task<TrackingResults> ReadWithinTransactionAsync(IReadOnlyList<Guid> authorizedAssignmentIds,
        IReadOnlyList<TrackingFieldKey> authorizedFieldKeys, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(authorizedAssignmentIds);
        ArgumentNullException.ThrowIfNull(authorizedFieldKeys);
        cancellationToken.ThrowIfCancellationRequested();
        if (db.Database.IsSqlServer() && db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("La lectura requiere una transacción autorizada.");
        var evaluations = new Dictionary<Guid, TrackingEvaluation>();
        var fields = new Dictionary<TrackingFieldKey, TrackingValue>();
        var ids = authorizedAssignmentIds.Where(id => id != Guid.Empty).Distinct().ToArray();
        var requested = authorizedFieldKeys.Where(key => key.AssignmentId != Guid.Empty && key.FieldId != Guid.Empty).ToHashSet();
        if (ids.Length == 0) return new(evaluations, fields);

        // Leer antes del bloqueo de capacidad evita invertir el orden de bloqueo de los escritores de resultados.
        var rows = await (from assignment in db.ActivityAssignments.AsNoTracking()
                          where ids.Contains(assignment.Id)
                          join result in db.ActivityResults.AsNoTracking() on assignment.Id equals result.AssignmentId into matching
                          from result in matching.DefaultIfEmpty()
                          select new { assignment.Id, assignment.CriterionSnapshot, assignment.TemplateSnapshot,
                              HasResult = result != null, Values = result == null ? null : result.Values })
            .ToArrayAsync(cancellationToken);
        var state = await capability.ReadLockedAsync(cancellationToken);
        if (state is not (SyncCapabilityState.ClosedWithoutConfirmations or SyncCapabilityState.SendingEnabled or SyncCapabilityState.ConfirmationsImported))
            return new(evaluations, fields);

        foreach (var row in rows.OrderBy(item => item.Id))
        {
            var evidence = await evidenceReader.ReadAsync(row.Id, cancellationToken);
            if (evidence.Status == SyncEvidenceStatus.Unavailable ||
                (!row.HasResult && (evidence.Status == SyncEvidenceStatus.Confirmed || evidence.HasTemporaryProtection))) continue;
            var projection = ActivityTrackingResultsProjection.Project(row.CriterionSnapshot, row.TemplateSnapshot, row.HasResult, row.Values);
            if (projection is null) continue;
            evaluations.Add(row.Id, projection.Evaluation);
            foreach (var (fieldId, value) in projection.Fields)
            {
                var key = new TrackingFieldKey(row.Id, fieldId);
                if (requested.Contains(key)) fields.Add(key, value);
            }
        }
        return new(evaluations, fields);
    }
}
