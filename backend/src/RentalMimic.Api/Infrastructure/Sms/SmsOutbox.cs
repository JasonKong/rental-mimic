using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RentalMimic.Api.Infrastructure.Data;

namespace RentalMimic.Api.Infrastructure.Sms;

/// <summary>A text message to a customer (M22), kept until and after it is sent.</summary>
public sealed class SmsMessage
{
    public long Id { get; set; }

    public string To { get; set; } = string.Empty;

    public string Purpose { get; set; } = string.Empty;

    public string Text { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? SentAt { get; set; }
}

internal sealed class SmsMessageConfiguration : IEntityTypeConfiguration<SmsMessage>
{
    public void Configure(EntityTypeBuilder<SmsMessage> message)
    {
        message.ToTable("SmsOutbox");
        message.Property(m => m.To).HasMaxLength(30);
        message.Property(m => m.Purpose).HasMaxLength(40).IsUnicode(false);
        message.Property(m => m.Text).HasMaxLength(320);
        message.HasIndex(m => m.Id).HasFilter("[SentAt] IS NULL").HasDatabaseName("IX_SmsOutbox_Unsent");
    }
}

/// <summary>Queues texts in the caller's unit of work, so they are saved with what they are about.</summary>
public sealed class SmsOutbox(AppDbContext db)
{
    public void Queue(string to, string purpose, string text, DateTimeOffset now) =>
        db.Set<SmsMessage>().Add(new SmsMessage
        {
            To = to,
            Purpose = purpose,
            Text = text.Length > 320 ? text[..320] : text,
            CreatedAt = now,
        });
}

public interface ISmsSender
{
    Task SendAsync(SmsMessage message, CancellationToken ct);
}

/// <summary>The only sender there is: no text leaves the app. It logs that one would have.</summary>
internal sealed partial class FakeSmsSender(ILogger<FakeSmsSender> logger) : ISmsSender
{
    public Task SendAsync(SmsMessage message, CancellationToken ct)
    {
        LogSent(message.Id, message.Purpose);
        return Task.CompletedTask;
    }

    // Neither the number nor the text: both are about a customer.
    [LoggerMessage(Level = LogLevel.Information, Message = "Text {Id} ({Purpose}) would have been sent.")]
    private partial void LogSent(long id, string purpose);
}

/// <summary>Hands the unsent texts to the sender, oldest first.</summary>
public sealed class SmsDelivery(AppDbContext db, ISmsSender sender, TimeProvider time)
{
    private const int Batch = 500;

    public async Task SendPendingAsync(CancellationToken ct)
    {
        var waiting = await db.Set<SmsMessage>().Where(m => m.SentAt == null).OrderBy(m => m.Id).Take(Batch).ToListAsync(ct);
        foreach (var message in waiting)
        {
            await sender.SendAsync(message, ct);
            message.SentAt = time.GetUtcNow();
            await db.SaveChangesAsync(ct);
        }
    }
}
