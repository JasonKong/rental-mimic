namespace RentalMimic.Api.Infrastructure;

/// <summary>
/// A clock that starts at a set instant and then runs in real time. The demo container uses it
/// when <see cref="StartKey"/> is set, so that end-to-end tests meet the same day on every run;
/// no other environment reads the setting.
/// </summary>
public sealed class StartedClock(TimeProvider real, DateTimeOffset start) : TimeProvider
{
    public const string StartKey = "Clock:Start";

    private readonly long _started = real.GetTimestamp();

    public override DateTimeOffset GetUtcNow() => start.ToUniversalTime() + real.GetElapsedTime(_started);

    public override long GetTimestamp() => real.GetTimestamp();

    public override long TimestampFrequency => real.TimestampFrequency;

    public override TimeZoneInfo LocalTimeZone => real.LocalTimeZone;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
        real.CreateTimer(callback, state, dueTime, period);

    /// <summary>The application's clock: a started one in Demo when <see cref="StartKey"/> is set, the system's otherwise.</summary>
    public static TimeProvider For(IHostEnvironment environment, IConfiguration configuration) =>
        environment.IsDemo() && configuration.GetValue<DateTimeOffset?>(StartKey) is { } start
            ? new StartedClock(System, start)
            : System;
}
