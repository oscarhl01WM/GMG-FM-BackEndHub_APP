using Hub.Business.Students;
using Xunit;

namespace Hub.UnitTests.Students;

public sealed class StudentCrmRateLimiterTests
{
    [Fact]
    public async Task ConsecutiveRequestsArePacedAndCancellationIsRespected()
    {
        var clock = new FakeClock();
        var waits = new List<TimeSpan>();
        var limiter = new StudentCrmRateLimiter(clock, TimeSpan.FromMilliseconds(200), (delay, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            waits.Add(delay);
            clock.Advance(delay);
            return Task.CompletedTask;
        });
        await limiter.WaitAsync(default);
        await limiter.WaitAsync(default);
        Assert.Equal(TimeSpan.FromMilliseconds(200), Assert.Single(waits));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => limiter.WaitAsync(cancelled.Token));
    }

    [Fact]
    public async Task RetryAfterDelaysNextRequestButNotLeaseReleaseBeyondNormalSpacing()
    {
        var clock = new FakeClock();
        var waits = new List<TimeSpan>();
        var limiter = new StudentCrmRateLimiter(clock, TimeSpan.FromSeconds(1), (delay, _) =>
        { waits.Add(delay); clock.Advance(delay); return Task.CompletedTask; });
        await limiter.WaitAsync(default);
        await limiter.DeferAsync(TimeSpan.FromMinutes(5), default);
        await limiter.WaitForSpacingAsync(default);
        Assert.Equal(TimeSpan.FromSeconds(1), waits[0]);
        await limiter.WaitAsync(default);
        Assert.Equal(TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(1), waits[1]);
    }

    private sealed class FakeClock : TimeProvider
    {
        private DateTimeOffset now = new(2026, 12, 28, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan duration) => now += duration;
    }
}
