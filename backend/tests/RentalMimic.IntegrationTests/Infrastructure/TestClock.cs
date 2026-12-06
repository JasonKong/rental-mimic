using Microsoft.Extensions.Time.Testing;

namespace RentalMimic.IntegrationTests.Infrastructure;

/// <summary>
/// The clock the API reads during tests. A <see cref="FakeTimeProvider"/> cannot be set back, so
/// each test gets a new one, starting at the same moment, behind this one long-lived instance.
/// </summary>
public sealed class TestClock(DateTimeOffset start) : TimeProvider
{
    /// <summary>The current test's clock: advance it with <c>Advance</c> or <c>SetUtcNow</c>.</summary>
    public FakeTimeProvider Fake { get; private set; } = new(start);

    public void Reset() => Fake = new FakeTimeProvider(start);

    public override DateTimeOffset GetUtcNow() => Fake.GetUtcNow();

    public override long GetTimestamp() => Fake.GetTimestamp();

    public override long TimestampFrequency => Fake.TimestampFrequency;

    public override TimeZoneInfo LocalTimeZone => Fake.LocalTimeZone;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
        Fake.CreateTimer(callback, state, dueTime, period);
}
