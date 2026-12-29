namespace Hub.Models.Students;

public enum OwnerLookupOutcome { None, Found, NotFound, Ambiguous }

/// <summary>Resultado de resolver una cuenta local, sin duplicar su correo.</summary>
public sealed class StudentCrmOwnerLookupRecord
{
    private StudentCrmOwnerLookupRecord() { }

    public StudentCrmOwnerLookupRecord(Guid accountId)
    {
        if (accountId == Guid.Empty) throw new ArgumentException("La cuenta es obligatoria.", nameof(accountId));
        AccountId = accountId;
    }

    public Guid AccountId { get; private set; }
    public long LookupGeneration { get; private set; }
    public OwnerLookupOutcome Outcome { get; private set; }
    public string? OwnerId { get; private set; }
    public DateTimeOffset? LookupAtUtc { get; private set; }
    public DateTimeOffset? LastFailureAtUtc { get; set; }
    public string? FailureCategory { get; set; }
    public DateTimeOffset? NextRetryAtUtc { get; set; }

    public bool IsFresh(DateTimeOffset now, TimeSpan interval) => interval > TimeSpan.Zero
        && LookupAtUtc is { } fetched && fetched <= now && now - fetched < interval;

    public void Invalidate()
    {
        LookupGeneration = checked(LookupGeneration + 1);
        Outcome = OwnerLookupOutcome.None;
        OwnerId = null;
        LookupAtUtc = null;
        LastFailureAtUtc = null;
        FailureCategory = null;
        NextRetryAtUtc = null;
    }

    public void RecordSuccess(OwnerLookupOutcome outcome, string? ownerId, DateTimeOffset atUtc)
    {
        if (outcome == OwnerLookupOutcome.None || !Enum.IsDefined(outcome))
            throw new ArgumentOutOfRangeException(nameof(outcome));
        if (outcome == OwnerLookupOutcome.Found && string.IsNullOrWhiteSpace(ownerId))
            throw new ArgumentException("El propietario es obligatorio cuando existe coincidencia.", nameof(ownerId));
        if (outcome != OwnerLookupOutcome.Found && ownerId is not null)
            throw new ArgumentException("Un resultado sin coincidencia única no puede asociar propietario.", nameof(ownerId));
        Outcome = outcome;
        OwnerId = ownerId;
        LookupAtUtc = atUtc.ToUniversalTime();
        LastFailureAtUtc = null;
        FailureCategory = null;
        NextRetryAtUtc = null;
    }

    public bool TryRecordSuccess(long generation, OwnerLookupOutcome outcome, string? ownerId, DateTimeOffset atUtc)
    {
        if (generation != LookupGeneration) return false;
        RecordSuccess(outcome, ownerId, atUtc);
        return true;
    }

    public void RecordFailure(string category, DateTimeOffset atUtc, DateTimeOffset nextRetryAtUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(category);
        if (category.Length > 64) throw new ArgumentOutOfRangeException(nameof(category));
        if (nextRetryAtUtc < atUtc) throw new ArgumentOutOfRangeException(nameof(nextRetryAtUtc));
        LastFailureAtUtc = atUtc.ToUniversalTime();
        FailureCategory = category;
        NextRetryAtUtc = nextRetryAtUtc.ToUniversalTime();
    }
}
