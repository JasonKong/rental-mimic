using RentalMimic.Api.Infrastructure.Telemetry;

namespace RentalMimic.Api.Infrastructure.Idempotency;

/// <summary>Removes idempotency records older than 24 hours, once an hour.</summary>
public sealed partial class IdempotencyCleanup(IServiceScopeFactory scopes, TimeProvider time, ILogger<IdempotencyCleanup> logger)
    : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, time);
        do
        {
            using var run = TelemetrySetup.Jobs.StartActivity("Remove expired idempotency records");
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var removed = await scope.ServiceProvider.GetRequiredService<IdempotencyStore>().RemoveExpiredAsync(stoppingToken);
                LogRemoved(removed);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogFailed(exception);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Removed {Count} expired idempotency records.")]
    private partial void LogRemoved(int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Removing expired idempotency records failed; the next run tries again.")]
    private partial void LogFailed(Exception exception);
}
