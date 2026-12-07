using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace RentalMimic.Api.Infrastructure.Security;

/// <summary>The token the storefront's server sends to show a request comes from it (M11).</summary>
public sealed class StorefrontTokenOptions
{
    public const string SectionName = "Storefront";

    /// <summary>Empty, as in development by default, means no request is taken to be the storefront's.</summary>
    public string ApiToken { get; set; } = string.Empty;
}

/// <summary>
/// Who a request's rate limits count against. Usually the connection's address: with no proxy in
/// front, nothing else can be trusted to name the client. A request that carries the storefront's
/// token (<see cref="TokenHeader"/>) comes from the storefront's server, which is one address for
/// every visitor; it names the visitor it passes a request on for in <see cref="VisitorHeader"/>,
/// and sends neither header's visitor for its own reads.
/// </summary>
public static class ClientAddress
{
    public const string TokenHeader = "X-Storefront-Token";

    public const string VisitorHeader = "X-Storefront-Visitor";

    /// <summary>The partition of the storefront's own reads.</summary>
    public const string Storefront = "storefront";

    public static IServiceCollection AddClientAddress(this IServiceCollection services, IConfiguration configuration) =>
        services.Configure<StorefrontTokenOptions>(configuration.GetSection(StorefrontTokenOptions.SectionName));

    /// <summary>
    /// The client to count the request against: the connection's address, the visitor the
    /// storefront names, or null for the storefront's own reads.
    /// </summary>
    public static string? Of(HttpContext context)
    {
        if (!IsFromStorefront(context))
        {
            return context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        }

        var visitor = context.Request.Headers[VisitorHeader].ToString().Trim();
        return visitor.Length == 0 ? null : "visitor " + visitor;
    }

    /// <summary>
    /// The address to record for the request (M12): the visitor the storefront names when that is
    /// an IP address, and otherwise the connection's.
    /// </summary>
    public static string? ForRecord(HttpContext context)
    {
        if (IsFromStorefront(context)
            && IPAddress.TryParse(context.Request.Headers[VisitorHeader].ToString().Trim(), out var visitor))
        {
            return visitor.ToString();
        }

        return context.Connection.RemoteIpAddress?.ToString();
    }

    /// <summary>Whether the request carries the storefront's token. Compared in constant time.</summary>
    public static bool IsFromStorefront(HttpContext context)
    {
        var expected = context.RequestServices.GetRequiredService<IOptions<StorefrontTokenOptions>>().Value.ApiToken;
        var given = context.Request.Headers[TokenHeader].ToString();
        return expected.Length > 0
            && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(expected));
    }
}
