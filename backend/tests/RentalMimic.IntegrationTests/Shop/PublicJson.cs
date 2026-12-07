using System.Net;
using System.Text.Json;
using RentalMimic.IntegrationTests.Infrastructure;

namespace RentalMimic.IntegrationTests.Shop;

/// <summary>The design's M11 rule that public responses carry only what a visitor may see.</summary>
internal static class PublicJson
{
    /// <summary>
    /// Every property path in <paramref name="json"/>, such as <c>children[].slug</c>: what a
    /// response carries, to compare with the list of what it may.
    /// </summary>
    public static SortedSet<string> FieldsOf(string json)
    {
        using var document = JsonDocument.Parse(json);
        var fields = new SortedSet<string>(StringComparer.Ordinal);
        Walk(document.RootElement, "", fields);
        return fields;
    }

    /// <summary>The fields of a public endpoint's response, which must be 200.</summary>
    public static async Task<SortedSet<string>> FieldsAsync(this HttpClient client, string path)
    {
        var response = await client.SendJsonAsync(HttpMethod.Get, path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return FieldsOf(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    private static void Walk(JsonElement element, string path, SortedSet<string> fields)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    var child = path.Length == 0 ? property.Name : $"{path}.{property.Name}";
                    fields.Add(child);
                    Walk(property.Value, child, fields);
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    Walk(item, path + "[]", fields);
                }

                break;
        }
    }
}
