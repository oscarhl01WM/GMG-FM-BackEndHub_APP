using System.Data;
using Hub.Business.ActivityResults;
using Hub.Business.Reports;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Hub.Repositories.Reports;

/// <summary>Lee valores por asignación autorizada y conserva la guardia de sincronización.</summary>
public sealed class StudentActivityResultsValuesSource(HubDbContext db, ISyncCapabilityStateReader capability,
    ISyncEvidenceReader evidenceReader) : IIndividualResultsSource
{
    public async Task<IReadOnlyDictionary<Guid, IndividualResult>> ReadAsync(IReadOnlyList<Guid> authorizedAssignmentIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(authorizedAssignmentIds);
        var ids = authorizedAssignmentIds.Where(id => id != Guid.Empty).Distinct().ToArray();
        var projected = new Dictionary<Guid, IndividualResult>();
        if (ids.Length == 0) return projected;
        // La captura externa conserva la propiedad y duración de su transacción.
        if (db.Database.CurrentTransaction is { } current &&
            current.GetDbTransaction().IsolationLevel != IsolationLevel.Serializable)
            throw new InvalidOperationException("La captura requiere aislamiento serializable.");
        await using var transaction = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        // El orden de lectura y bloqueo coincide con los escritores y la consulta existente de seguimiento.
        var rows = await (from assignment in db.ActivityAssignments.AsNoTracking()
                          where ids.Contains(assignment.Id)
                          join result in db.ActivityResults.AsNoTracking() on assignment.Id equals result.AssignmentId into matching
                          from result in matching.DefaultIfEmpty()
                          select new { assignment.Id, assignment.CriterionSnapshot, assignment.TemplateSnapshot,
                              HasResult = result != null, Values = result == null ? null : result.Values })
            .ToArrayAsync(cancellationToken);
        var state = await capability.ReadLockedAsync(cancellationToken);
        if (state is not (SyncCapabilityState.ClosedWithoutConfirmations or SyncCapabilityState.SendingEnabled or SyncCapabilityState.ConfirmationsImported))
            return projected;
        foreach (var row in rows.OrderBy(item => item.Id))
        {
            var evidence = await evidenceReader.ReadAsync(row.Id, cancellationToken);
            if (evidence.Status == SyncEvidenceStatus.Unavailable ||
                (!row.HasResult && (evidence.Status == SyncEvidenceStatus.Confirmed || evidence.HasTemporaryProtection))) continue;
            var result = StudentActivityResultsProjection.Project(row.CriterionSnapshot, row.TemplateSnapshot, row.HasResult, row.Values);
            if (result is not null) projected.Add(row.Id, result);
        }
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return projected;
    }
}
