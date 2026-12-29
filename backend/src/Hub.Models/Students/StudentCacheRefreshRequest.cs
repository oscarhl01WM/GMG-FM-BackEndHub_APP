namespace Hub.Models.Students;

public enum StudentCacheWorkState { Pending, Running, Completed, Partial, Failed }

/// <summary>Estado durable de una ejecución de actualización sin datos personales.</summary>
public sealed class StudentCacheRefreshRequest
{
    private StudentCacheRefreshRequest() { }

    public StudentCacheRefreshRequest(Guid id, string kind, string deduplicationKey, DateTimeOffset requestedAtUtc)
    {
        if (id == Guid.Empty) throw new ArgumentException("La ejecución es obligatoria.", nameof(id));
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        ArgumentException.ThrowIfNullOrWhiteSpace(deduplicationKey);
        Id = id;
        Kind = kind;
        DeduplicationKey = deduplicationKey;
        RequestedAtUtc = requestedAtUtc.ToUniversalTime();
    }

    public Guid Id { get; private set; }
    public string Kind { get; private set; } = null!;
    public string DeduplicationKey { get; private set; } = null!;
    public StudentCacheWorkState State { get; private set; }
    public DateTimeOffset RequestedAtUtc { get; private set; }
    public DateTimeOffset? StartedAtUtc { get; set; }
    public DateTimeOffset? FinishedAtUtc { get; private set; }
    public DateTimeOffset? NextAttemptAtUtc { get; set; }
    public int AttemptCount { get; set; }
    public string? OutcomeCategory { get; set; }
    public int ProcessedCount { get; private set; }
    public int SucceededCount { get; private set; }
    public int FailedCount { get; private set; }
    public long LeaseGeneration { get; set; }
    public Guid? LastProcessedTargetId { get; private set; }

    public bool TryStart(long leaseGeneration, DateTimeOffset nowUtc, int maxAttempts)
    {
        if (leaseGeneration <= 0) throw new ArgumentOutOfRangeException(nameof(leaseGeneration));
        if (maxAttempts < 1) throw new ArgumentOutOfRangeException(nameof(maxAttempts));
        var now = nowUtc.ToUniversalTime();
        if (State is StudentCacheWorkState.Completed or StudentCacheWorkState.Partial or StudentCacheWorkState.Failed ||
            (State == StudentCacheWorkState.Running && LeaseGeneration == leaseGeneration) || NextAttemptAtUtc > now) return false;
        if (AttemptCount >= maxAttempts)
        {
            State = SucceededCount > 0 ? StudentCacheWorkState.Partial : StudentCacheWorkState.Failed;
            FinishedAtUtc = now;
            OutcomeCategory = "retry_exhausted";
            return false;
        }
        AttemptCount = checked(AttemptCount + 1);
        LeaseGeneration = leaseGeneration;
        StartedAtUtc ??= now;
        NextAttemptAtUtc = null;
        OutcomeCategory = null;
        State = StudentCacheWorkState.Running;
        return true;
    }

    public void RecordSuccess() { EnsureOpen(); SucceededCount++; ProcessedCount++; }
    public void RecordFailure() { EnsureOpen(); FailedCount++; ProcessedCount++; }

    public void RecordBatch(int succeeded, int failed, Guid lastTargetId)
    {
        EnsureOpen();
        if (succeeded < 0 || failed < 0 || (long)succeeded + failed == 0 || lastTargetId == Guid.Empty)
            throw new ArgumentException("El resultado del lote no es válido.");
        var nextSucceeded = checked(SucceededCount + succeeded);
        var nextFailed = checked(FailedCount + failed);
        var nextProcessed = checked(ProcessedCount + succeeded + failed);
        SucceededCount = nextSucceeded;
        FailedCount = nextFailed;
        ProcessedCount = nextProcessed;
        LastProcessedTargetId = lastTargetId;
    }

    public void ApplyPersistedCompletion(StudentCacheRefreshRequest persisted)
    {
        ArgumentNullException.ThrowIfNull(persisted);
        if (Id != persisted.Id || persisted.State is not (StudentCacheWorkState.Completed or StudentCacheWorkState.Partial or StudentCacheWorkState.Failed))
            throw new ArgumentException("La ejecución persistida no coincide.", nameof(persisted));
        State = persisted.State;
        FinishedAtUtc = persisted.FinishedAtUtc;
        OutcomeCategory = persisted.OutcomeCategory;
        ProcessedCount = persisted.ProcessedCount;
        SucceededCount = persisted.SucceededCount;
        FailedCount = persisted.FailedCount;
        LastProcessedTargetId = persisted.LastProcessedTargetId;
    }

    public void Finish(bool allTargetsProcessed, bool hadError, DateTimeOffset finishedAtUtc)
    {
        EnsureOpen();
        State = allTargetsProcessed && !hadError && FailedCount == 0
            ? StudentCacheWorkState.Completed
            : SucceededCount > 0 ? StudentCacheWorkState.Partial : StudentCacheWorkState.Failed;
        if (State != StudentCacheWorkState.Completed && string.IsNullOrWhiteSpace(OutcomeCategory))
            OutcomeCategory = hadError || !allTargetsProcessed ? "processing_failed" : "source_unavailable";
        FinishedAtUtc = finishedAtUtc.ToUniversalTime();
    }

    private void EnsureOpen()
    {
        if (State is StudentCacheWorkState.Completed or StudentCacheWorkState.Partial or StudentCacheWorkState.Failed)
            throw new InvalidOperationException("La ejecución ya terminó.");
    }
}
