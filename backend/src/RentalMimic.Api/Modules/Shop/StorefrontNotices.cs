using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.Extensions.Options;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Telemetry;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;

namespace RentalMimic.Api.Modules.Shop;

/// <summary>A cache tag the storefront has not been told about yet (M11): the outbox's row.</summary>
public sealed class StorefrontNotice
{
    public long Id { get; set; }

    public string Tag { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Sends that failed so far.</summary>
    public int Attempts { get; set; }

    public DateTimeOffset NextAttemptAt { get; set; }
}

internal sealed class StorefrontNoticeConfiguration : IEntityTypeConfiguration<StorefrontNotice>
{
    public void Configure(EntityTypeBuilder<StorefrontNotice> builder)
    {
        builder.ToTable("StorefrontNotices");
        builder.Property(n => n.Tag).HasMaxLength(StorefrontTags.MaxLength).IsUnicode(false);
        builder.HasIndex(n => n.NextAttemptAt);
    }
}

/// <summary>Where the API tells the storefront what changed. Both empty, as in the tests and by default in development, means no storefront.</summary>
public sealed class StorefrontNoticeOptions
{
    public const string SectionName = "Storefront";

    /// <summary>The storefront's <c>POST /hooks/revalidate</c>, such as <c>http://localhost:5190/hooks/revalidate</c>.</summary>
    public string RevalidateUrl { get; set; } = string.Empty;

    /// <summary>The bearer token the hook expects: at least 32 characters.</summary>
    public string RevalidateSecret { get; set; } = string.Empty;

    public bool Enabled => RevalidateUrl.Length > 0;

    internal bool IsValid() =>
        !Enabled
        || (Uri.TryCreate(RevalidateUrl, UriKind.Absolute, out var url)
            && (url.Scheme == Uri.UriSchemeHttp || url.Scheme == Uri.UriSchemeHttps)
            && RevalidateSecret.Length >= 32);
}

/// <summary>
/// The storefront's cache tags and which changes drop them. They are coarse on purpose: a product's
/// change can move it to another category or change the counts, so it drops the category reads
/// anyway, and the storefront reads again only when a page is next visited.
/// </summary>
public static class StorefrontTags
{
    public const string Categories = "categories";
    public const string Products = "products";
    public const string Branches = "branches";
    public const int MaxLength = 256;

    private static readonly string[] Catalogue = [Categories, Products];
    private static readonly string[] BranchPages = [Branches];

    /// <summary>The tags a change to <paramref name="entity"/> drops; none for what the storefront does not show.</summary>
    public static IReadOnlyList<string> Of(object entity) => entity switch
    {
        Category or Product or ProductImage => Catalogue,
        Region or Branch or BranchOpeningHours or BranchClosure => BranchPages,
        _ => [],
    };
}

/// <summary>
/// Adds a <see cref="StorefrontNotice"/> for each tag a save drops, in the same save and so in the
/// same transaction: a change that fails, or a transaction rolled back, leaves none. Records nothing
/// without a storefront, and sees nothing saved around the change tracker (<c>ExecuteUpdate</c>).
/// </summary>
public sealed class StorefrontNoticeInterceptor(IOptions<StorefrontNoticeOptions> options, TimeProvider time)
    : SaveChangesInterceptor
{
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Record(eventData.Context);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Record(eventData.Context);
        return ValueTask.FromResult(result);
    }

    private void Record(DbContext? context)
    {
        if (context is null || !options.Value.Enabled)
        {
            return;
        }

        var entries = context.ChangeTracker.Entries().ToList();
        var tags = new SortedSet<string>(
            entries.Where(IsChange).SelectMany(entry => StorefrontTags.Of(entry.Entity)),
            StringComparer.Ordinal);

        // A save tried again (a retried connection) must not add the same notices twice.
        tags.ExceptWith(entries
            .Where(entry => entry.State == EntityState.Added)
            .Select(entry => entry.Entity)
            .OfType<StorefrontNotice>()
            .Select(notice => notice.Tag));
        if (tags.Count == 0)
        {
            return;
        }

        var now = time.GetUtcNow();
        context.Set<StorefrontNotice>().AddRange(tags.Select(tag => new StorefrontNotice
        {
            Tag = tag,
            CreatedAt = now,
            NextAttemptAt = now,
        }));
    }

    private static bool IsChange(EntityEntry entry) =>
        entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted;
}

/// <summary>
/// Sends the due notices to the storefront in one request and deletes them once it answers 2xx.
/// Otherwise each is tried again later, after 5 seconds, doubling up to 5 minutes, and given up
/// after 20 tries; a cached read expires after an hour anyway.
/// </summary>
public sealed partial class StorefrontNoticeSender(
    AppDbContext db,
    IHttpClientFactory clients,
    IOptions<StorefrontNoticeOptions> options,
    TimeProvider time,
    ILogger<StorefrontNoticeSender> logger)
{
    public const string HttpClientName = "storefront";
    public const int BatchSize = 100;
    public const int MaxAttempts = 20;
    public static readonly TimeSpan FirstRetry = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan LongestRetry = TimeSpan.FromMinutes(5);

    /// <summary>How long to wait after the <paramref name="attempts"/>th failed send.</summary>
    public static TimeSpan RetryAfter(int attempts)
    {
        var seconds = FirstRetry.TotalSeconds * Math.Pow(2, Math.Clamp(attempts, 1, 30) - 1);
        return TimeSpan.FromSeconds(Math.Min(seconds, LongestRetry.TotalSeconds));
    }

    /// <summary>Sends what is due now; the number of notices the storefront took.</summary>
    public async Task<int> SendDueAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var due = await db.Set<StorefrontNotice>()
            .Where(n => n.NextAttemptAt <= now)
            .OrderBy(n => n.Id)
            .Take(BatchSize)
            .ToListAsync(ct);
        if (due.Count == 0)
        {
            return 0;
        }

        var tags = due.Select(n => n.Tag).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var delivered = await PostAsync(tags, ct);
        if (delivered)
        {
            db.RemoveRange(due);
        }
        else
        {
            foreach (var notice in due)
            {
                notice.Attempts++;
                if (notice.Attempts >= MaxAttempts)
                {
                    db.Remove(notice);
                    LogGaveUp(notice.Tag, notice.Attempts);
                }
                else
                {
                    notice.NextAttemptAt = now + RetryAfter(notice.Attempts);
                }
            }
        }

        await db.SaveChangesAsync(ct);
        return delivered ? due.Count : 0;
    }

    private async Task<bool> PostAsync(string[] tags, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, options.Value.RevalidateUrl)
        {
            Content = JsonContent.Create(new { tags }),
        };
        request.Headers.Authorization = new("Bearer", options.Value.RevalidateSecret);
        try
        {
            using var response = await clients.CreateClient(HttpClientName).SendAsync(request, ct);
            if (response.IsSuccessStatusCode)
            {
                return true;
            }

            LogRefused((int)response.StatusCode);
            return false;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            LogUnreachable(exception);
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The storefront answered {Status} to a notice; it is tried again later.")]
    private partial void LogRefused(int status);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The storefront could not be reached; its notices are tried again later.")]
    private partial void LogUnreachable(Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Gave up telling the storefront about {Tag} after {Attempts} tries; its cached reads expire within the hour.")]
    private partial void LogGaveUp(string tag, int attempts);
}

/// <summary>Runs <see cref="StorefrontNoticeSender"/> every two seconds, when there is a storefront.</summary>
public sealed partial class StorefrontNoticeService(
    IServiceScopeFactory scopes,
    IOptions<StorefrontNoticeOptions> options,
    TimeProvider time,
    ILogger<StorefrontNoticeService> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
        {
            return;
        }

        using var timer = new PeriodicTimer(Interval, time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var sender = scope.ServiceProvider.GetRequiredService<StorefrontNoticeSender>();
                int sent;
                do
                {
                    using var run = TelemetrySetup.Jobs.StartActivity("Send storefront notices");
                    sent = await sender.SendDueAsync(stoppingToken);
                }
                while (sent == StorefrontNoticeSender.BatchSize);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogFailed(exception);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Sending storefront notices failed; the next run tries again.")]
    private partial void LogFailed(Exception exception);
}
