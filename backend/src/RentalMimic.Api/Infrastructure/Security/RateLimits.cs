using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using RentalMimic.Api.Infrastructure.Errors;

namespace RentalMimic.Api.Infrastructure.Security;

/// <summary>How many requests one client may make in each window.</summary>
public abstract class RateLimitOptions
{
    public int PermitLimit { get; set; }

    public TimeSpan Window { get; set; } = TimeSpan.FromMinutes(1);
}

/// <summary>Sign-in attempts per client address.</summary>
public sealed class SignInLimitOptions : RateLimitOptions
{
    public const string SectionName = "RateLimiting:SignIn";

    public SignInLimitOptions() => PermitLimit = 10;
}

/// <summary>Requests to the public API (M11) per client address.</summary>
public sealed class PublicLimitOptions : RateLimitOptions
{
    public const string SectionName = "RateLimiting:Public";

    public PublicLimitOptions() => PermitLimit = 120;
}

/// <summary>
/// The API's rate limits: a fixed number of requests per client in each window, counted against
/// the address <see cref="ClientAddress"/> names. Requests over a limit get 429
/// <c>TOO_MANY_REQUESTS</c> with <c>Retry-After</c>.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="SignIn"/>: Identity's lockout stops guessing one account's password; this slows
/// guessing across many accounts.
/// </para>
/// <para>
/// <see cref="Public"/>: the anonymous catalogue reads. The storefront's own server reads are not
/// counted: it serves every visitor from one address and caches what it reads, so a per-address
/// limit would only throttle all visitors together.
/// </para>
/// </remarks>
public static class RateLimits
{
    public const string SignIn = "sign-in";

    public const string Public = "public";

    public static IServiceCollection AddRateLimits(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<SignInLimitOptions>(configuration.GetSection(SignInLimitOptions.SectionName));
        services.Configure<PublicLimitOptions>(configuration.GetSection(PublicLimitOptions.SectionName));
        services.AddClientAddress(configuration);
        services.AddRateLimiter(limiter =>
        {
            limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            limiter.AddPolicy(SignIn, context =>
                FixedWindow(OptionsFor(context, SignIn), ClientAddress.Of(context) ?? ClientAddress.Storefront));
            limiter.AddPolicy(Public, context => ClientAddress.Of(context) is { } client
                ? FixedWindow(OptionsFor(context, Public), client)
                : RateLimitPartition.GetNoLimiter(ClientAddress.Storefront));
            limiter.OnRejected = async (context, ct) =>
            {
                var http = context.HttpContext;
                var policy = http.GetEndpoint()?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName;
                var wait = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter)
                    ? retryAfter
                    : OptionsFor(http, policy).Window;
                var seconds = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds));
                http.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
                await ApiProblem
                    .Create(
                        StatusCodes.Status429TooManyRequests,
                        ErrorCodes.TooManyRequests,
                        policy == SignIn ? "Too many sign-in attempts." : "Too many requests.",
                        $"Try again in {seconds} seconds.")
                    .ExecuteAsync(http);
            };
        });
        return services;
    }

    private static RateLimitOptions OptionsFor(HttpContext context, string? policy) => policy == SignIn
        ? context.RequestServices.GetRequiredService<IOptions<SignInLimitOptions>>().Value
        : context.RequestServices.GetRequiredService<IOptions<PublicLimitOptions>>().Value;

    private static RateLimitPartition<string> FixedWindow(RateLimitOptions options, string client) =>
        RateLimitPartition.GetFixedWindowLimiter(
            client,
            _ => new FixedWindowRateLimiterOptions { PermitLimit = options.PermitLimit, Window = options.Window, QueueLimit = 0 });
}
