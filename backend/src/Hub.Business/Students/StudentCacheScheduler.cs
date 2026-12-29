namespace Hub.Business.Students;

public readonly record struct StudentCacheScheduleDecision(bool Due, DateTimeOffset NextScheduledAtUtc);

/// <summary>Calcula oportunidades periódicas sin crear una acumulación de trabajos atrasados.</summary>
public static class StudentCacheScheduler
{
    public static StudentCacheScheduleDecision Evaluate(DateTimeOffset nextScheduledAtUtc, int intervalHours,
        DateTimeOffset nowUtc)
    {
        if (intervalHours is < 1 or > 8) throw new ArgumentOutOfRangeException(nameof(intervalHours));
        var next = nextScheduledAtUtc.ToUniversalTime();
        var now = nowUtc.ToUniversalTime();
        if (now < next) return new(false, next);

        var interval = TimeSpan.FromHours(intervalHours).Ticks;
        var elapsedIntervals = (now - next).Ticks / interval + 1;
        return new(true, next.AddTicks(checked(elapsedIntervals * interval)));
    }
}
