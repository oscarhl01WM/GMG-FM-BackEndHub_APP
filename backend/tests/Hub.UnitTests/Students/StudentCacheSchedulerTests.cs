using Hub.Business.Students;
using Xunit;

namespace Hub.UnitTests.Students;

public sealed class StudentCacheSchedulerTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 28, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void EightHourSchedule_ProvidesThreeOpportunitiesInADay()
    {
        var next = Start;
        for (var i = 0; i < 3; i++)
        {
            var result = StudentCacheScheduler.Evaluate(next, 8, Start.AddHours(8 * i));
            Assert.True(result.Due);
            next = result.NextScheduledAtUtc;
        }
        Assert.Equal(Start.AddHours(24), next);
    }

    [Fact]
    public void RestartAfterMultipleMissedOpportunities_RecoversOnlyOneAndRetainsCadence()
    {
        var result = StudentCacheScheduler.Evaluate(Start, 8, Start.AddHours(25));
        Assert.True(result.Due);
        Assert.Equal(Start.AddHours(32), result.NextScheduledAtUtc);
    }

    [Fact]
    public void BeforeDue_DoesNotAdvanceSchedule()
    {
        var result = StudentCacheScheduler.Evaluate(Start.AddHours(8), 8, Start.AddHours(1));
        Assert.False(result.Due);
        Assert.Equal(Start.AddHours(8), result.NextScheduledAtUtc);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(9)]
    public void InvalidFrequency_IsRejected(int hours) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => StudentCacheScheduler.Evaluate(Start, hours, Start));
}
