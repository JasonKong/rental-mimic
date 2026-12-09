using System.Diagnostics;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MimeKit;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Telemetry;

namespace RentalMimic.Api.Infrastructure.Email;

/// <summary>Puts emails in the outbox.</summary>
public sealed class EmailOutbox(AppDbContext db, TimeProvider time)
{
    /// <summary>
    /// Adds the email to the context. It is written by the caller's next save, in the same
    /// transaction as the change it belongs to, so a change that fails sends nothing.
    /// </summary>
    public EmailMessage Queue(string to, string purpose, EmailContent content)
    {
        var now = time.GetUtcNow();
        var message = new EmailMessage
        {
            To = to,
            Subject = content.Subject,
            TextBody = content.Text,
            HtmlBody = content.Html,
            Purpose = purpose,
            CreatedAt = now,
            NextAttemptAt = now,
        };
        db.Set<EmailMessage>().Add(message);
        return message;
    }
}

/// <summary>An email as the transport sends it.</summary>
public sealed record OutgoingEmail(string From, string To, string Subject, string Text, string Html);

/// <summary>Sends one email, or throws when it was not accepted.</summary>
public interface IEmailTransport
{
    Task SendAsync(OutgoingEmail email, CancellationToken ct);
}

/// <summary>
/// SMTP with MailKit: a connection for each email, which is plenty for sign-up and password
/// emails. Secured as <c>Email:SmtpSecurity</c> says (TLS when the server offers it, by default;
/// Mailpit, in development and CI, does not), and logged in when <c>Email:SmtpUser</c> is set.
/// </summary>
public sealed class SmtpEmailTransport(IOptions<EmailOptions> options) : IEmailTransport
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    public async Task SendAsync(OutgoingEmail email, CancellationToken ct)
    {
        var message = new MimeMessage();
        message.From.Add(MailboxAddress.Parse(email.From));
        message.To.Add(MailboxAddress.Parse(email.To));
        message.Subject = email.Subject;
        message.Body = new BodyBuilder { TextBody = email.Text, HtmlBody = email.Html }.ToMessageBody();

        using var client = new SmtpClient { Timeout = (int)Timeout.TotalMilliseconds };
        await client.ConnectAsync(options.Value.SmtpHost, options.Value.SmtpPort, options.Value.SmtpSecurity.ToSocketOptions(), ct);
        if (options.Value.SmtpUser.Length > 0)
        {
            await client.AuthenticateAsync(options.Value.SmtpUser, options.Value.SmtpPassword, ct);
        }

        await client.SendAsync(new SendRequest(message), ct);
        await client.DisconnectAsync(quit: true, ct);
    }
}

/// <summary>
/// Sends the due emails one by one and records each result at once. A failed send is tried again
/// after 1 minute, doubling up to 1 hour, and given up after 10 tries. A sent or given-up email
/// loses its bodies, and is deleted 30 days later.
/// </summary>
public sealed partial class EmailSender(
    AppDbContext db,
    IEmailTransport transport,
    IOptions<EmailOptions> options,
    TimeProvider time,
    ILogger<EmailSender> logger)
{
    public const int BatchSize = 20;
    public const int MaxAttempts = 10;
    public static readonly TimeSpan FirstRetry = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan LongestRetry = TimeSpan.FromHours(1);
    public static readonly TimeSpan KeepFor = TimeSpan.FromDays(30);

    /// <summary>How long to wait after the <paramref name="attempts"/>th failed send.</summary>
    public static TimeSpan RetryAfter(int attempts)
    {
        var minutes = FirstRetry.TotalMinutes * Math.Pow(2, Math.Clamp(attempts, 1, 30) - 1);
        return TimeSpan.FromMinutes(Math.Min(minutes, LongestRetry.TotalMinutes));
    }

    /// <summary>Sends what is due now; the number of emails tried.</summary>
    public async Task<int> SendDueAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var due = await db.Set<EmailMessage>()
            .Where(m => m.NextAttemptAt != null && m.NextAttemptAt <= now)
            .OrderBy(m => m.Id)
            .Take(BatchSize)
            .ToListAsync(ct);
        foreach (var message in due)
        {
            await SendAsync(message, ct);
            await db.SaveChangesAsync(ct);
        }

        return due.Count;
    }

    /// <summary>Deletes the emails sent or given up more than <see cref="KeepFor"/> ago; the number deleted.</summary>
    public Task<int> DeleteOldAsync(CancellationToken ct)
    {
        var before = time.GetUtcNow() - KeepFor;
        return db.Set<EmailMessage>()
            .Where(m => m.NextAttemptAt == null && (m.SentAt ?? m.CreatedAt) < before)
            .ExecuteDeleteAsync(ct);
    }

    private async Task SendAsync(EmailMessage message, CancellationToken ct)
    {
        using var activity = TelemetrySetup.Jobs.StartActivity("Send email");
        activity?.SetTag("email.purpose", message.Purpose);
        activity?.SetTag("email.attempt", message.Attempts + 1);
        try
        {
            await transport.SendAsync(
                new OutgoingEmail(options.Value.From, message.To, message.Subject, message.TextBody ?? string.Empty, message.HtmlBody ?? string.Empty),
                ct);
            message.SentAt = time.GetUtcNow();
            message.NextAttemptAt = null;
            message.LastError = null;
            DropBodies(message);
        }
        catch (Exception exception) when (!ct.IsCancellationRequested)
        {
            activity?.SetStatus(ActivityStatusCode.Error, exception.GetType().Name);
            message.Attempts++;
            message.LastError = Shorten($"{exception.GetType().Name}: {exception.Message}");
            if (message.Attempts >= MaxAttempts)
            {
                message.NextAttemptAt = null;
                DropBodies(message);
                LogGaveUp(message.Id, message.Purpose, message.Attempts);
            }
            else
            {
                message.NextAttemptAt = time.GetUtcNow() + RetryAfter(message.Attempts);
                LogFailed(exception, message.Id, message.Purpose, message.Attempts);
            }
        }
    }

    private static void DropBodies(EmailMessage message)
    {
        message.TextBody = null;
        message.HtmlBody = null;
    }

    private static string Shorten(string error) =>
        error.Length <= EmailMessageConfiguration.MaxErrorLength ? error : error[..EmailMessageConfiguration.MaxErrorLength];

    [LoggerMessage(Level = LogLevel.Warning, Message = "Email {Id} ({Purpose}) was not sent, try {Attempts}; it is tried again later.")]
    private partial void LogFailed(Exception exception, long id, string purpose, int attempts);

    [LoggerMessage(Level = LogLevel.Error, Message = "Gave up sending email {Id} ({Purpose}) after {Attempts} tries.")]
    private partial void LogGaveUp(long id, string purpose, int attempts);
}

/// <summary>
/// Runs <see cref="EmailSender"/> every 5 seconds when there is an SMTP host, and deletes the old
/// emails once an hour.
/// </summary>
public sealed partial class EmailService(
    IServiceScopeFactory scopes,
    IOptions<EmailOptions> options,
    TimeProvider time,
    ILogger<EmailService> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan CleanUpEvery = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
        {
            return;
        }

        DateTimeOffset? cleanedAt = null;
        using var timer = new PeriodicTimer(Interval, time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var sender = scope.ServiceProvider.GetRequiredService<EmailSender>();
                while (await sender.SendDueAsync(stoppingToken) == EmailSender.BatchSize)
                {
                }

                if (cleanedAt is null || time.GetUtcNow() - cleanedAt >= CleanUpEvery)
                {
                    await sender.DeleteOldAsync(stoppingToken);
                    cleanedAt = time.GetUtcNow();
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogFailed(exception);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Sending emails failed; the next run tries again.")]
    private partial void LogFailed(Exception exception);
}

public static class EmailSetup
{
    public static IServiceCollection AddEmail(this IServiceCollection services)
    {
        services.AddOptions<EmailOptions>()
            .BindConfiguration(EmailOptions.SectionName)
            .Validate(
                options => options.IsValid(),
                "Email:From must be a name and address, Email:SiteUrl an http or https URL without a query, Email:SmtpPort between 1 and 65535, Email:SmtpSecurity one of Auto, StartTls, Tls and None, and Email:SmtpUser and Email:SmtpPassword both set or both empty.")
            .ValidateOnStart();
        services.AddScoped<EmailOutbox>();
        services.AddScoped<EmailSender>();
        services.AddSingleton<IEmailTransport, SmtpEmailTransport>();
        services.AddHostedService<EmailService>();
        return services;
    }
}
