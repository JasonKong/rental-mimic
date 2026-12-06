using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Time.Testing;
using RentalMimic.Api.Infrastructure;

namespace RentalMimic.UnitTests.Infrastructure;

public sealed class StartedClockTests
{
    private static readonly DateTimeOffset Start = new(2027, 3, 2, 9, 0, 0, TimeSpan.FromHours(13));

    [Fact]
    public void It_starts_at_the_set_instant_and_runs_with_the_real_clock()
    {
        var real = new FakeTimeProvider(new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.Zero));
        var clock = new StartedClock(real, Start);

        var first = clock.GetUtcNow();
        real.Advance(TimeSpan.FromMinutes(90));

        Assert.Equal(Start.ToUniversalTime(), first);
        Assert.Equal(TimeSpan.Zero, first.Offset);
        Assert.Equal(Start.AddMinutes(90), clock.GetUtcNow());
    }

    [Theory]
    [InlineData("Demo", "2027-03-02T09:00:00+13:00", true)]
    [InlineData("Demo", null, false)]
    [InlineData("Development", "2027-03-02T09:00:00+13:00", false)]
    [InlineData("Production", "2027-03-02T09:00:00+13:00", false)]
    public void Only_the_demo_reads_the_start(string environmentName, string? start, bool started)
    {
        var environment = new HostingEnvironment { EnvironmentName = environmentName };
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [StartedClock.StartKey] = start })
            .Build();

        var clock = StartedClock.For(environment, configuration);

        Assert.Equal(started, clock is StartedClock);
        if (started)
        {
            Assert.InRange(clock.GetUtcNow(), Start, Start.AddMinutes(1));
        }
    }
}
