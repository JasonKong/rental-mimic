using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace RentalMimic.Api.Infrastructure.Storage;

/// <summary>
/// Where product images' bytes live (M11), by key: the SHA-256 of the bytes in hex, then the
/// extension, such as <c>3f…a9.png</c>. Saving a key that is already there changes nothing, since
/// the same key means the same bytes. A folder for now; object storage could stand in later.
/// </summary>
public interface IImageStore
{
    Task SaveAsync(string key, ReadOnlyMemory<byte> bytes, CancellationToken ct);

    /// <summary>The bytes, or null when there is no such image.</summary>
    Task<Stream?> OpenAsync(string key, CancellationToken ct);

    Task DeleteAsync(string key, CancellationToken ct);
}

public static partial class ImageKeys
{
    /// <summary>The key of <paramref name="bytes"/> of type <paramref name="contentType"/>.</summary>
    public static string For(ReadOnlySpan<byte> bytes, string contentType) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)) + "." + ImageHeader.Extensions[contentType];

    /// <summary>Whether <paramref name="key"/> has the shape of a key, so it can never name another path.</summary>
    public static bool IsValid(string? key) => key is not null && Shape().IsMatch(key);

    /// <summary>The content type a key's extension stands for.</summary>
    public static string ContentTypeOf(string key) =>
        ImageHeader.Extensions.Single(e => key.EndsWith("." + e.Value, StringComparison.Ordinal)).Key;

    [GeneratedRegex("^[0-9a-f]{64}\\.(png|jpg|webp)$")]
    private static partial Regex Shape();
}

public sealed class StorageOptions
{
    public const string SectionName = "Storage";

    /// <summary>The images' folder; a relative path is under the app's content root.</summary>
    public string ImagesPath { get; set; } = "data/images";
}

/// <summary>Images as files in one folder (<c>Storage:ImagesPath</c>; a volume in compose).</summary>
public sealed class FolderImageStore(IOptions<StorageOptions> options, IHostEnvironment environment) : IImageStore
{
    private readonly string _root = Path.GetFullPath(Path.Combine(environment.ContentRootPath, options.Value.ImagesPath));

    public async Task SaveAsync(string key, ReadOnlyMemory<byte> bytes, CancellationToken ct)
    {
        var path = PathOf(key);
        if (File.Exists(path))
        {
            return;
        }

        Directory.CreateDirectory(_root);

        // Written aside and then moved, so a reader never sees half a file.
        var temporary = Path.Combine(_root, $".{Guid.NewGuid():N}.tmp");
        await File.WriteAllBytesAsync(temporary, bytes.ToArray(), ct);
        try
        {
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    public Task<Stream?> OpenAsync(string key, CancellationToken ct)
    {
        var path = PathOf(key);
        Stream? stream = File.Exists(path)
            ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 64 * 1024, useAsync: true)
            : null;
        return Task.FromResult(stream);
    }

    public Task DeleteAsync(string key, CancellationToken ct)
    {
        File.Delete(PathOf(key));
        return Task.CompletedTask;
    }

    private string PathOf(string key) => ImageKeys.IsValid(key)
        ? Path.Combine(_root, key)
        : throw new ArgumentException($"'{key}' is not an image key.", nameof(key));
}

/// <summary>Images in memory, for tests.</summary>
public sealed class InMemoryImageStore : IImageStore
{
    private readonly ConcurrentDictionary<string, byte[]> _images = new(StringComparer.Ordinal);

    public bool Contains(string key) => _images.ContainsKey(key);

    public Task SaveAsync(string key, ReadOnlyMemory<byte> bytes, CancellationToken ct)
    {
        _images.TryAdd(key, bytes.ToArray());
        return Task.CompletedTask;
    }

    public Task<Stream?> OpenAsync(string key, CancellationToken ct) =>
        Task.FromResult<Stream?>(_images.TryGetValue(key, out var bytes) ? new MemoryStream(bytes, writable: false) : null);

    public Task DeleteAsync(string key, CancellationToken ct)
    {
        _images.TryRemove(key, out _);
        return Task.CompletedTask;
    }
}

public static class StorageSetup
{
    public static IServiceCollection AddImageStore(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<StorageOptions>(configuration.GetSection(StorageOptions.SectionName));
        return services.AddSingleton<IImageStore, FolderImageStore>();
    }
}
