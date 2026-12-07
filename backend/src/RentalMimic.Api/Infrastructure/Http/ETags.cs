using Microsoft.AspNetCore.Http.HttpResults;
using RentalMimic.Api.Infrastructure.Errors;

namespace RentalMimic.Api.Infrastructure.Http;

/// <summary>
/// Optimistic concurrency over HTTP. A record's SQL Server <c>rowversion</c> travels as a strong
/// ETag (<c>"base64"</c>) and as a <c>version</c> field; updates must send it back in If-Match.
/// </summary>
public static class ETags
{
    public static string ToVersion(byte[] rowVersion) => Convert.ToBase64String(rowVersion);

    public static string Format(byte[] rowVersion) => $"\"{ToVersion(rowVersion)}\"";

    public static void Write(HttpResponse response, byte[] rowVersion) =>
        response.Headers.ETag = Format(rowVersion);

    /// <summary>A user's version is Identity's concurrency stamp, a GUID that changes with each update (M10).</summary>
    public static void Write(HttpResponse response, string stamp) =>
        response.Headers.ETag = $"\"{stamp}\"";

    /// <summary>As <see cref="CheckIfMatch(HttpRequest, byte[])"/>, for a concurrency stamp.</summary>
    public static ProblemHttpResult? CheckIfMatch(HttpRequest request, string? current)
    {
        var values = request.Headers.IfMatch;
        if (values.Count == 0 || string.IsNullOrWhiteSpace(values.ToString()))
        {
            return ApiProblem.VersionRequired();
        }

        return values.Count == 1 && string.Equals(values[0]?.Trim(), $"\"{current}\"", StringComparison.Ordinal)
            ? null
            : ApiProblem.StaleVersion();
    }

    /// <summary>
    /// Checks If-Match against the version that was just loaded. Returns a problem result
    /// (428 when the header is missing, 412 when it does not match), or null when it matches.
    /// </summary>
    public static ProblemHttpResult? CheckIfMatch(HttpRequest request, byte[] current)
    {
        var values = request.Headers.IfMatch;
        if (values.Count == 0 || string.IsNullOrWhiteSpace(values.ToString()))
        {
            return ApiProblem.VersionRequired();
        }

        return values.Count == 1 && TryParse(values[0], out var expected) && current.AsSpan().SequenceEqual(expected)
            ? null
            : ApiProblem.StaleVersion();
    }

    /// <summary>Parses one strong entity tag holding a base64 rowversion. Weak tags never match.</summary>
    public static bool TryParse(string? value, out byte[] rowVersion)
    {
        rowVersion = [];
        var raw = value?.Trim();
        if (raw is null || raw.Length < 2 || raw[0] != '"' || raw[^1] != '"')
        {
            return false;
        }

        var buffer = new byte[8];
        if (!Convert.TryFromBase64String(raw[1..^1], buffer, out var written) || written != 8)
        {
            return false;
        }

        rowVersion = buffer;
        return true;
    }
}
