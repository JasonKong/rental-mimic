using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MailKit.Security;
using MimeKit;

namespace RentalMimic.Api.Infrastructure.Email;

/// <summary>
/// An email in the outbox (M12): written in the same transaction as the change that sends it, and
/// sent later by <see cref="EmailSender"/>. Once sent it keeps when, and loses its bodies, which
/// hold the links.
/// </summary>
public sealed class EmailMessage
{
    public long Id { get; set; }

    public string To { get; set; } = string.Empty;

    public string Subject { get; set; } = string.Empty;

    public string? TextBody { get; set; }

    public string? HtmlBody { get; set; }

    /// <summary>What the email is for, such as <c>ConfirmEmail</c>: for the logs and the traces, which never name the recipient.</summary>
    public string Purpose { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Sends that failed so far.</summary>
    public int Attempts { get; set; }

    /// <summary>When to try next; null once the email is sent or given up.</summary>
    public DateTimeOffset? NextAttemptAt { get; set; }

    public DateTimeOffset? SentAt { get; set; }

    public string? LastError { get; set; }
}

internal sealed class EmailMessageConfiguration : IEntityTypeConfiguration<EmailMessage>
{
    public const int MaxErrorLength = 500;

    public void Configure(EntityTypeBuilder<EmailMessage> builder)
    {
        builder.ToTable("EmailOutbox");
        builder.Property(m => m.To).HasMaxLength(256);
        builder.Property(m => m.Subject).HasMaxLength(200);
        builder.Property(m => m.Purpose).HasMaxLength(40).IsUnicode(false);
        builder.Property(m => m.LastError).HasMaxLength(MaxErrorLength);
        builder.HasIndex(m => m.NextAttemptAt).HasFilter("[NextAttemptAt] IS NOT NULL");
    }
}

/// <summary>
/// Where emails go and what their links point at. Without <see cref="SmtpHost"/>, as in the tests
/// and by default in development, nothing is sent and the outbox's rows wait.
/// </summary>
public sealed class EmailOptions
{
    public const string SectionName = "Email";

    public string SmtpHost { get; set; } = string.Empty;

    public int SmtpPort { get; set; } = 25;

    /// <summary>The login the server asks for, with <see cref="SmtpPassword"/>: both or neither. Neither, as for Mailpit, sends without logging in.</summary>
    public string SmtpUser { get; set; } = string.Empty;

    public string SmtpPassword { get; set; } = string.Empty;

    /// <summary>How the connection is secured; see <see cref="SmtpSecurity"/>.</summary>
    public SmtpSecurity SmtpSecurity { get; set; } = SmtpSecurity.Auto;

    /// <summary>The sender, a name and an address: the made-up company's, on a domain reserved for examples.</summary>
    public string From { get; set; } = "Mimic Hire <no-reply@mimic-hire.example>";

    /// <summary>The storefront's address, which every link in an email starts with.</summary>
    public string SiteUrl { get; set; } = "http://localhost:5190";

    public bool Enabled => SmtpHost.Length > 0;

    /// <summary>A port, a security mode, a login that is whole or absent, a sender with an address, and an absolute http or https site with nothing after its path.</summary>
    public bool IsValid() =>
        SmtpPort is > 0 and <= 65535
        && Enum.IsDefined(SmtpSecurity)
        && (SmtpUser.Length == 0) == (SmtpPassword.Length == 0)
        && MailboxAddress.TryParse(From, out var from)
        && from.Address.Contains('@', StringComparison.Ordinal)
        && Uri.TryCreate(SiteUrl, UriKind.Absolute, out var site)
        && (site.Scheme == Uri.UriSchemeHttp || site.Scheme == Uri.UriSchemeHttps)
        && site.Query.Length == 0
        && site.Fragment.Length == 0;

    /// <summary>
    /// A link to <paramref name="path"/> on the storefront, with <paramref name="query"/> encoded;
    /// the site's own path, if it has one, comes first.
    /// </summary>
    public string Link(string path, IReadOnlyDictionary<string, string> query)
    {
        var site = SiteUrl.TrimEnd('/');
        var values = string.Join('&', query.Select(p => Uri.EscapeDataString(p.Key) + "=" + Uri.EscapeDataString(p.Value)));
        return site + "/" + path.TrimStart('/') + (values.Length > 0 ? "?" + values : string.Empty);
    }
}

/// <summary>How the connection to the SMTP server is secured (<c>Email:SmtpSecurity</c>).</summary>
public enum SmtpSecurity
{
    /// <summary>TLS, started on the same port, when the server offers it; plain text when it does not, as Mailpit does not.</summary>
    Auto,

    /// <summary>TLS started on the same port (STARTTLS, usually port 587); the email is not sent without it.</summary>
    StartTls,

    /// <summary>TLS from the first byte (usually port 465).</summary>
    Tls,

    /// <summary>Plain text only.</summary>
    None,
}

public static class SmtpSecurityExtensions
{
    public static SecureSocketOptions ToSocketOptions(this SmtpSecurity security) => security switch
    {
        SmtpSecurity.Auto => SecureSocketOptions.StartTlsWhenAvailable,
        SmtpSecurity.StartTls => SecureSocketOptions.StartTls,
        SmtpSecurity.Tls => SecureSocketOptions.SslOnConnect,
        SmtpSecurity.None => SecureSocketOptions.None,
        _ => throw new ArgumentOutOfRangeException(nameof(security), security, null),
    };
}
