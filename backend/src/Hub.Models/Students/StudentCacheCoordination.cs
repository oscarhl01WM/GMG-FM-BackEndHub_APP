namespace Hub.Models.Students;

/// <summary>Lease compartido y generación para rechazar publicaciones antiguas.</summary>
public sealed class StudentCacheLease
{
    public required string Resource { get; set; }
    public Guid? HolderId { get; set; }
    public long Generation { get; set; }
    public DateTimeOffset ExpiresAtUtc { get; set; }
    public DateTimeOffset RenewedAtUtc { get; set; }

    public bool TryAcquire(Guid holder, DateTimeOffset nowUtc, TimeSpan duration)
    {
        Validate(holder, duration);
        var now = nowUtc.ToUniversalTime();
        if (HolderId is not null && ExpiresAtUtc > now) return false;
        var generation = checked(Generation + 1);
        var expires = now.Add(duration);
        HolderId = holder;
        Generation = generation;
        RenewedAtUtc = now;
        ExpiresAtUtc = expires;
        return true;
    }

    public bool TryRenew(Guid holder, long generation, DateTimeOffset nowUtc, TimeSpan duration)
    {
        Validate(holder, duration);
        var now = nowUtc.ToUniversalTime();
        if (HolderId != holder || Generation != generation || ExpiresAtUtc <= now) return false;
        ExpiresAtUtc = now.Add(duration);
        RenewedAtUtc = now;
        return true;
    }

    public bool TryRelease(Guid holder, long generation, DateTimeOffset nowUtc)
    {
        var now = nowUtc.ToUniversalTime();
        if (holder == Guid.Empty || HolderId != holder || Generation != generation || ExpiresAtUtc <= now) return false;
        HolderId = null;
        ExpiresAtUtc = now;
        return true;
    }

    private static void Validate(Guid holder, TimeSpan duration)
    {
        if (holder == Guid.Empty) throw new ArgumentException("El titular es obligatorio.", nameof(holder));
        if (duration <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(duration));
    }
}

/// <summary>Próxima oportunidad de actualización periódica compartida.</summary>
public sealed class StudentCacheSchedule
{
    public required string Resource { get; set; }
    public DateTimeOffset NextScheduledAtUtc { get; set; }
    public int IntervalHours { get; set; }
}
