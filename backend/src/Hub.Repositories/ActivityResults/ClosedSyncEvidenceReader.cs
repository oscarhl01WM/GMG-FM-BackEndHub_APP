using Hub.Business.ActivityResults;

namespace Hub.Repositories.ActivityResults;

/// <summary>Declara ausencia solo si una fuente autoritativa confirma que el envío permanece cerrado.</summary>
public sealed class ClosedSyncEvidenceReader(ISyncCapabilityStateReader state) : ISyncEvidenceReader
{
    public async Task<SyncEvidenceReadResult> ReadAsync(Guid assignmentId, CancellationToken cancellationToken)
    {
        if (assignmentId == Guid.Empty) throw new ArgumentException("La asignación es obligatoria.", nameof(assignmentId));
        var current = await state.ReadLockedAsync(cancellationToken);
        return current == SyncCapabilityState.ClosedWithoutConfirmations
            ? SyncEvidenceReadResult.AuthoritativeAbsent()
            : SyncEvidenceReadResult.Unavailable();
    }
}