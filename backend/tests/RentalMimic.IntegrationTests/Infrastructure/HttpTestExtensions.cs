using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RentalMimic.IntegrationTests.Infrastructure;

public static class TestJson
{
    /// <summary>The API's JSON settings: camelCase names and enums as strings.</summary>
    public static JsonSerializerOptions Options { get; } =
        new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
}

public static class HttpTestExtensions
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Sends <paramref name="body"/> as JSON (if any), with an <c>If-Match</c> header (if any).</summary>
    public static async Task<HttpResponseMessage> SendJsonAsync(
        this HttpClient client, HttpMethod method, string url, object? body = null, string? ifMatch = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(url, UriKind.Relative));
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: TestJson.Options);
        }

        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        return await client.SendAsync(request, Ct);
    }

    public static async Task<T> ReadJsonAsync<T>(this HttpResponseMessage response)
    {
        var value = await response.Content.ReadFromJsonAsync<T>(TestJson.Options, Ct);
        Assert.NotNull(value);
        return value;
    }

    /// <summary>Reads a 200 (or other success) body, failing with the response text otherwise.</summary>
    public static async Task<T> ReadOkJsonAsync<T>(this HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        Assert.True(
            response.StatusCode == expected,
            $"Expected {(int)expected}, got {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        return await response.ReadJsonAsync<T>();
    }

    /// <summary>The strong ETag for a row version, as the API formats it.</summary>
    public static string ETagOf(byte[] rowVersion) => $"\"{Convert.ToBase64String(rowVersion)}\"";
}
