namespace Hub.Business.ActivityResults;

/// <summary>Evidencia histórica aportada por un proveedor confiable, nunca por el cliente.</summary>
public sealed record SyncEvidence(Guid AssignmentId, bool Success, IReadOnlyCollection<Guid> SentFieldIds, DateTimeOffset? ConfirmedAt);
public enum SyncEvidenceStatus { Unavailable, AuthoritativeAbsent, Confirmed }

/// <summary>Distingue ausencia autoritativa de una fuente indisponible.</summary>
public sealed class SyncEvidenceReadResult
{
    private SyncEvidenceReadResult(SyncEvidenceStatus status, SyncEvidence? evidence) { Status = status; Evidence = evidence; }
    public SyncEvidenceStatus Status { get; }
    public SyncEvidence? Evidence { get; }
    public bool HasTemporaryProtection { get; private init; }
    public string? TemporarySendState { get; private init; }
    public IReadOnlyCollection<Guid> TemporaryProtectedFieldIds { get; private init; } = [];
    public static SyncEvidenceReadResult Unavailable() => new(SyncEvidenceStatus.Unavailable, null);
    public static SyncEvidenceReadResult AuthoritativeAbsent() => new(SyncEvidenceStatus.AuthoritativeAbsent, null);
    public static SyncEvidenceReadResult Confirmed(SyncEvidence evidence) => new(SyncEvidenceStatus.Confirmed, evidence ?? throw new ArgumentNullException(nameof(evidence)));
    public SyncEvidenceReadResult WithTemporaryProtection(IReadOnlyCollection<Guid> fieldIds, string state = "queued")
    {
        ArgumentNullException.ThrowIfNull(fieldIds);
        if (state is not ("queued" or "dispatching" or "unknown") || fieldIds.Any(id => id == Guid.Empty) || fieldIds.Distinct().Count() != fieldIds.Count)
            throw new ArgumentException("Los campos protegidos no son válidos.", nameof(fieldIds));
        return new(Status, Evidence) { HasTemporaryProtection = true, TemporarySendState = state, TemporaryProtectedFieldIds = fieldIds.ToArray() };
    }
}

/// <summary>Su implementación debe coordinar lecturas y mutaciones con activación e importación de confirmaciones.</summary>
public interface ISyncEvidenceReader
{
    Task<SyncEvidenceReadResult> ReadAsync(Guid assignmentId, CancellationToken cancellationToken);
}
/// <summary>Estado institucional que controla si puede declararse ausencia de evidencia.</summary>
public enum SyncCapabilityState { Unknown = 0, ClosedWithoutConfirmations = 1, SendingEnabled = 2, ConfirmationsImported = 3 }

/// <summary>Lee bajo un bloqueo retenido hasta finalizar la transacción; futuras transiciones usan el mismo protocolo.</summary>
public interface ISyncCapabilityStateReader
{
    Task<SyncCapabilityState> ReadLockedAsync(CancellationToken cancellationToken);
}

/// <summary>Habilitación y verificación del historial para el ambiente en ejecución.</summary>
public interface IActivitySendSafetyPolicy
{
    bool Enabled { get; }
    bool HistoryVerified { get; }
}
