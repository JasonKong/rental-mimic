using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using RentalMimic.Api.Infrastructure.Errors;

namespace RentalMimic.Api.Infrastructure.Security;

/// <summary>How many sign-in attempts one client address may make in each window.</summary>
public sealed class SignInLimitOptions
{
    public const string SectionName = "RateLimiting:SignIn";

    public int PermitLimit { get; set; } = 10;

    public TimeSpan Window { get; set; } = TimeSpan.FromMinutes(1);
}

/// <summary>
/// Limits sign-in attempts per client address, a fixed number in each window. Identity's lockout
/// stops guessing one account's password; this slows guessing across many accounts. Attempts over
/// the limit get 429 <c>TOO_MANY_REQUESTS</c> with <c>Retry-After</c>. The address is the
/// connection's: with no proxy in front, nothing else can be trusted to name the client.
/// </summary>
public static class SignInRateLimit
{
    public const string Policy = "sign-in";

    public static IServiceCollection AddSignInRateLimit(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<SignInLimitOptions>(configuration.GetSection(SignInLimitOptions.SectionName));
        services.AddRateLimiter(limiter =>
        {
            limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            limiter.AddPolicy(Policy, context =>
            {
                var options = context.RequestServices.GetRequiredService<IOptions<SignInLimitOptions>>().Value;
                return RateLimitPartition.GetFixedWindowLimiter(
                    context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    _ => new FixedWindowRateLimiterOptions { PermitLimit = options.PermitLimit, Window = options.Window, QueueLimit = 0 });
            });
            limiter.OnRejected = async (context, ct) =>
            {
                var http = context.HttpContext;
                var wait = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter)
                    ? retryAfter
                    : http.RequestServices.GetRequiredService<IOptions<SignInLimitOptions>>().Value.Window;
                var seconds = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds));
                http.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
                await ApiProblem
                    .Create(
                        StatusCodes.Status429TooManyRequests,
                        ErrorCodes.TooManyRequests,
                        "Too many sign-in attempts.",
                        $"Try again in {seconds} seconds.")
                    .ExecuteAsync(http);
            };
        });
        return services;
    }
}
