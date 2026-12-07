using System.Globalization;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Infrastructure.Telemetry;

namespace RentalMimic.Api.Modules.Shop;

/// <summary>Cart changes per customer login (M13): each one locks units.</summary>
public sealed class CartLimitOptions : RateLimitOptions
{
    public const string SectionName = "RateLimiting:Cart";

    public CartLimitOptions() => PermitLimit = 30;
}

/// <summary>
/// The cart's limit, counted per login rather than per address: the rate limiter runs before
/// sign-in is known, so the cart's endpoints check it themselves, once the login is.
/// </summary>
internal sealed class CartLimiter(IOptions<CartLimitOptions> options) : IDisposable
{
    private readonly PartitionedRateLimiter<string> _limiter = PartitionedRateLimiter.Create<string, string>(login =>
        RateLimitPartition.GetFixedWindowLimiter(
            login,
            _ => new FixedWindowRateLimiterOptions { PermitLimit = options.Value.PermitLimit, Window = options.Value.Window, QueueLimit = 0 }));

    public TimeSpan Window => options.Value.Window;

    public RateLimitLease Acquire(string login) => _limiter.AttemptAcquire(login);

    public void Dispose() => _limiter.Dispose();
}

/// <summary>Refuses a cart change over the login's limit with 429 <c>TOO_MANY_REQUESTS</c> and <c>Retry-After</c>.</summary>
internal sealed class CartLimitFilter(CartLimiter limiter) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        using var lease = limiter.Acquire(http.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty);
        if (lease.IsAcquired)
        {
            return await next(context);
        }

        var wait = lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter) ? retryAfter : limiter.Window;
        var seconds = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds));
        http.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
        return ApiProblem.Create(
            StatusCodes.Status429TooManyRequests, ErrorCodes.TooManyRequests, "Too many requests.", $"Try again in {seconds} seconds.");
    }
}

/// <summary>Deletes the carts that have had no line for a day (M13).</summary>
public static class CartCleanup
{
    public static Task<int> RemoveEmptyAsync(AppDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var before = now - ShopCartRules.EmptyLifetime;
        return db.Carts().Where(c => !c.Lines.Any() && (c.UpdatedAt ?? c.CreatedAt) < before).ExecuteDeleteAsync(ct);
    }
}

/// <summary>Runs <see cref="CartCleanup"/> once an hour.</summary>
internal sealed partial class CartCleanupService(IServiceScopeFactory scopes, TimeProvider time, ILogger<CartCleanupService> logger)
    : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, time);
        do
        {
            using var run = TelemetrySetup.Jobs.StartActivity("Remove empty carts");
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                LogRemoved(await CartCleanup.RemoveEmptyAsync(db, time.GetUtcNow(), stoppingToken));
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogFailed(exception);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Removed {Count} empty carts.")]
    private partial void LogRemoved(int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Removing empty carts failed; the next run tries again.")]
    private partial void LogFailed(Exception exception);
}
