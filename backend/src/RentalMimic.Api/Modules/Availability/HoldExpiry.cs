using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Telemetry;
using RentalMimic.Api.Modules.LiveBoard;

namespace RentalMimic.Api.Modules.Availability;

/// <summary>
/// Rule 3: marks expired holds <c>Released</c>. An expired hold stopped counting the moment it
/// expired; this only tidies up, so that the bookings index holds live bookings.
/// </summary>
public sealed class HoldExpiry(AppDbContext db, TimeProvider time, BoardChanges board)
{
    /// <summary>Returns how many holds it released, and tells the boards of their assets' branches.</summary>
    public async Task<int> ReleaseExpiredAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var expired = db.Bookings()
            .Where(b => b.Status == BookingStatus.Active && b.ExpiresAt != null && b.ExpiresAt <= now);
        var assets = await board.AssetsOfAsync(expired, ct);
        var released = await expired.ExecuteUpdateAsync(
            set => set
                .SetProperty(b => b.Status, BookingStatus.Released)
                .SetProperty(b => b.UpdatedAt, now)
                .SetProperty(b => b.UpdatedBy, (int?)null),
            ct);
        if (released > 0)
        {
            await board.AssetsChangedAsync(db, assets, ct);
        }

        return released;
    }
}

/// <summary>Runs <see cref="HoldExpiry"/> once a minute.</summary>
public sealed partial class HoldExpiryService(IServiceScopeFactory scopes, TimeProvider time, ILogger<HoldExpiryService> logger)
    : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, time);
        do
        {
            using var run = TelemetrySetup.Jobs.StartActivity("Release expired holds");
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var released = await scope.ServiceProvider.GetRequiredService<HoldExpiry>().ReleaseExpiredAsync(stoppingToken);
                LogReleased(released);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogFailed(exception);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Released {Count} expired holds.")]
    private partial void LogReleased(int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Releasing expired holds failed; the next run tries again.")]
    private partial void LogFailed(Exception exception);
}
