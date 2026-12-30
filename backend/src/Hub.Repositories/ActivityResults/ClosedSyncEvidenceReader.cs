using Hub.Business.ActivityResults;

namespace Hub.Repositories.ActivityResults;

/// <summary>El lector anterior no puede comprobar el historial y conserva el fallo cerrado.</summary>
public sealed class ClosedSyncEvidenceReader(ISyncCapabilityStateReader state) : ISyncEvidenceReader
{
    public async Task<SyncEvidenceReadResult> ReadAsync(Guid assignmentId, CancellationToken cancellationToken)
    {
        if (assignmentId == Guid.Empty) throw new ArgumentException("La asignación es obligatoria.", nameof(assignmentId));
        await state.ReadLockedAsync(cancellationToken);
        return SyncEvidenceReadResult.Unavailable();
    }
}
