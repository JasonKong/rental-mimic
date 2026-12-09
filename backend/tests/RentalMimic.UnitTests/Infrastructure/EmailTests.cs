using MailKit.Security;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RentalMimic.Api.Infrastructure.Email;

namespace RentalMimic.UnitTests.Infrastructure;

/// <summary>The design's M12 email rules: how a body is built, when a failed send is tried again, and which settings start the API.</summary>
public sealed class EmailTests
{
    [Fact]
    public void Both_bodies_carry_the_blocks_in_order_with_the_footer()
    {
        var email = new EmailBuilder("Confirm your email")
            .Paragraph("Kia ora Ana,")
            .Link("Confirm your email", "https://shop.example/account/confirm?token=abc&email=ana%40example.test")
            .Paragraph("The link works for 3 days.")
            .Build();

        Assert.Equal("Confirm your email", email.Subject);
        Assert.Equal(
            "Kia ora Ana,\n\nConfirm your email:\nhttps://shop.example/account/confirm?token=abc&email=ana%40example.test\n\n"
            + "The link works for 3 days.\n\n-- \n" + EmailBuilder.Footer + "\n",
            email.Text);
        Assert.Contains(
            "<p>Kia ora Ana,</p><p><a href=\"https://shop.example/account/confirm?token=abc&amp;email=ana%40example.test\">Confirm your email</a></p>"
            + "<p>The link works for 3 days.</p>",
            email.Html,
            StringComparison.Ordinal);
        Assert.Contains(EmailBuilder.Footer, email.Html, StringComparison.Ordinal);
    }

    [Fact]
    public void What_a_visitor_typed_cannot_add_markup_or_a_second_header_line()
    {
        var email = new EmailBuilder("Hello <b>Ana</b>\r\nBcc: someone@example.test")
            .Paragraph("Kia ora <script>alert(1)</script> & \"friends\",")
            .Build();

        Assert.Equal("Hello <b>Ana</b> Bcc: someone@example.test", email.Subject);
        Assert.DoesNotContain("<script>", email.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("<b>", email.Html, StringComparison.Ordinal);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt; &amp; &quot;friends&quot;", email.Html, StringComparison.Ordinal);
        // Plain text is not markup, so it keeps what was typed.
        Assert.StartsWith("Kia ora <script>alert(1)</script> & \"friends\",", email.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("mailto:ana@example.test")]
    [InlineData("/account/confirm")]
    public void A_link_must_be_absolute_http_or_https(string url)
    {
        Assert.Throws<ArgumentException>(() => new EmailBuilder("Subject").Link("Click", url));
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 4)]
    [InlineData(6, 32)]
    [InlineData(7, 60)]
    [InlineData(9, 60)]
    public void A_failed_send_waits_1_minute_doubling_to_1_hour(int attempts, int minutes)
    {
        Assert.Equal(TimeSpan.FromMinutes(minutes), EmailSender.RetryAfter(attempts));
    }

    [Fact]
    public void The_default_settings_are_valid_and_send_nothing()
    {
        var options = new EmailOptions();

        Assert.True(options.IsValid());
        Assert.False(options.Enabled);
    }

    [Theory]
    [InlineData("SmtpPort", "0")]
    [InlineData("SmtpPort", "65536")]
    [InlineData("From", "no-reply")]
    [InlineData("From", "Mimic Hire")]
    [InlineData("From", "")]
    [InlineData("SiteUrl", "localhost:5190")]
    [InlineData("SiteUrl", "/account")]
    [InlineData("SiteUrl", "ftp://shop.example")]
    [InlineData("SiteUrl", "https://shop.example/?from=email")]
    [InlineData("SiteUrl", "https://shop.example/#top")]
    public void A_bad_port_sender_or_site_is_invalid(string setting, string value)
    {
        var options = new EmailOptions();
        switch (setting)
        {
            case "SmtpPort":
                options.SmtpPort = int.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
                break;
            case "From":
                options.From = value;
                break;
            default:
                options.SiteUrl = value;
                break;
        }

        Assert.False(options.IsValid());
    }

    [Theory]
    [InlineData("mailer", "", false)]
    [InlineData("", "s3cret", false)]
    [InlineData("mailer", "s3cret", true)]
    [InlineData("", "", true)]
    public void A_login_is_valid_only_whole_or_absent(string user, string password, bool valid)
    {
        var options = new EmailOptions { SmtpUser = user, SmtpPassword = password };

        Assert.Equal(valid, options.IsValid());
    }

    [Fact]
    public void An_unknown_security_mode_is_invalid()
    {
        Assert.False(new EmailOptions { SmtpSecurity = (SmtpSecurity)99 }.IsValid());
    }

    [Theory]
    [InlineData(SmtpSecurity.Auto, SecureSocketOptions.StartTlsWhenAvailable)]
    [InlineData(SmtpSecurity.StartTls, SecureSocketOptions.StartTls)]
    [InlineData(SmtpSecurity.Tls, SecureSocketOptions.SslOnConnect)]
    [InlineData(SmtpSecurity.None, SecureSocketOptions.None)]
    public void Each_security_mode_is_a_socket_option(SmtpSecurity security, SecureSocketOptions expected)
    {
        Assert.Equal(expected, security.ToSocketOptions());
    }

    [Theory]
    [InlineData("https://shop.example", "https://shop.example/account/confirm?token=a%2Bb%2Fc%3D&email=ana%40example.test")]
    [InlineData("https://shop.example/", "https://shop.example/account/confirm?token=a%2Bb%2Fc%3D&email=ana%40example.test")]
    [InlineData("https://example.test/hire/", "https://example.test/hire/account/confirm?token=a%2Bb%2Fc%3D&email=ana%40example.test")]
    public void A_link_starts_with_the_site_and_encodes_its_query(string site, string expected)
    {
        var options = new EmailOptions { SiteUrl = site };

        var link = options.Link("/account/confirm", new Dictionary<string, string> { ["token"] = "a+b/c=", ["email"] = "ana@example.test" });

        Assert.Equal(expected, link);
    }

    [Fact]
    public async Task Without_an_smtp_host_the_email_job_stops_at_once()
    {
        using var service = new EmailService(null!, Options.Create(new EmailOptions()), TimeProvider.System, NullLogger<EmailService>.Instance);

        await service.StartAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(service.ExecuteTask);
        await service.ExecuteTask.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.True(service.ExecuteTask.IsCompletedSuccessfully);
    }
}
