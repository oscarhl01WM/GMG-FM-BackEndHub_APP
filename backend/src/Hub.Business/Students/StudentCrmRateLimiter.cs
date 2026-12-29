namespace Hub.Business.Students;

/// <summary>Separa las solicitudes CRM de estudiantes para limitar el ritmo por instancia.</summary>
public sealed class StudentCrmRateLimiter
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly TimeProvider clock;
    private readonly TimeSpan spacing;
    private readonly Func<TimeSpan, CancellationToken, Task> delay;
    private DateTimeOffset nextRequestAtUtc = DateTimeOffset.MinValue;
    private DateTimeOffset deferredUntilUtc = DateTimeOffset.MinValue;

    public StudentCrmRateLimiter(TimeProvider clock, TimeSpan spacing, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (spacing <= TimeSpan.Zero || spacing > TimeSpan.FromMinutes(1)) throw new ArgumentOutOfRangeException(nameof(spacing));
        this.clock = clock;
        this.spacing = spacing;
        this.delay = delay ?? Task.Delay;
    }

    public async Task WaitAsync(CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            var now = clock.GetUtcNow();
            var next = nextRequestAtUtc > deferredUntilUtc ? nextRequestAtUtc : deferredUntilUtc;
            while (next > now)
            {
                var remaining = next - now;
                await delay(remaining > TimeSpan.FromDays(20) ? TimeSpan.FromDays(20) : remaining, cancellationToken);
                now = clock.GetUtcNow();
            }
            nextRequestAtUtc = clock.GetUtcNow().Add(spacing);
        }
        finally { gate.Release(); }
    }

    public async Task DeferAsync(TimeSpan duration, CancellationToken cancellationToken)
    {
        if (duration < TimeSpan.Zero) duration = TimeSpan.Zero;
        await gate.WaitAsync(cancellationToken);
        try
        {
            var now = clock.GetUtcNow();
            var until = duration > DateTimeOffset.MaxValue - now ? DateTimeOffset.MaxValue : now.Add(duration);
            if (until > deferredUntilUtc) deferredUntilUtc = until;
        }
        finally { gate.Release(); }
    }

    public async Task WaitForSpacingAsync(CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            var remaining = nextRequestAtUtc - clock.GetUtcNow();
            if (remaining > TimeSpan.Zero) await delay(remaining, cancellationToken);
        }
        finally { gate.Release(); }
    }
}
