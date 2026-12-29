namespace Hub.Api.Students;

public sealed class StudentCacheOptions
{
    public int IntervalHours { get; set; } = 8;
    public int QueueCapacity { get; set; } = 1000;
    public int BatchSize { get; set; } = 100;
    public int LeaseSeconds { get; set; } = 120;
    public int RenewalSeconds { get; set; } = 30;
    public int PollSeconds { get; set; } = 5;
    public int MaxAttempts { get; set; } = 3;
    public int RequestSpacingMilliseconds { get; set; } = 200;
    public int RequestTimeoutSeconds { get; set; } = 20;
    public int DirectReadTimeoutSeconds { get; set; } = 30;

    public bool IsValid() => IntervalHours is >= 1 and <= 8 && QueueCapacity is >= 1 and <= 100000 &&
        BatchSize is >= 1 and <= 100 && LeaseSeconds is >= 30 and <= 3600 && RenewalSeconds >= 1 &&
        (long)RenewalSeconds * 2 < LeaseSeconds && PollSeconds is >= 1 and <= 300 && MaxAttempts is >= 1 and <= 10 &&
        RequestSpacingMilliseconds is >= 1 and <= 60000 && RequestTimeoutSeconds is >= 1 and <= 300 &&
        DirectReadTimeoutSeconds >= 1 && (long)DirectReadTimeoutSeconds + (RequestSpacingMilliseconds + 999L) / 1000 + 3 <= LeaseSeconds &&
        (long)LeaseSeconds - RenewalSeconds > (RequestSpacingMilliseconds + 999L) / 1000 + 3;
}
