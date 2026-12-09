using System.Diagnostics;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Email;
using RentalMimic.Api.Infrastructure.Telemetry;
using RentalMimic.IntegrationTests.Infrastructure;

namespace RentalMimic.IntegrationTests.Email;

/// <summary>
/// The email outbox (M12): emails are written with the change that sends them, sent over SMTP by
/// <see cref="EmailSender"/>, tried again when the server fails, and deleted once old.
/// </summary>
public sealed class EmailOutboxTests(ApiFactory api) : ApiTest(api)
{
    private const string Recipient = "ana@totara-earthworks.example";

    [Fact]
    public async Task A_queued_email_is_written_by_the_callers_save_and_not_by_a_rollback()
    {
        await using var host = EmailHost(FakeSmtpServer.ClosedPort());

        // Queued but never saved.
        await using (var scope = host.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<EmailOutbox>().Queue(Recipient, "Test", Content("Lost"));
        }

        await using (var scope = host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                await using var transaction = await db.Database.BeginTransactionAsync(Ct);
                scope.ServiceProvider.GetRequiredService<EmailOutbox>().Queue(Recipient, "Test", Content("Rolled back"));
                await db.SaveChangesAsync(Ct);
                await transaction.RollbackAsync(Ct);
            });
        }

        Assert.Empty(await MessagesAsync());

        await using (var scope = host.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<EmailOutbox>().Queue(Recipient, "Test", Content("Kept"));
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().SaveChangesAsync(Ct);
        }

        var message = Assert.Single(await MessagesAsync());
        var now = Api.Time.GetUtcNow();
        Assert.Equal(
            (Recipient, "Kept", "Test", now, now, 0, (DateTimeOffset?)null),
            (message.To, message.Subject, message.Purpose, message.CreatedAt, message.NextAttemptAt, message.Attempts, message.SentAt));
        Assert.Contains("Kept", message.TextBody, StringComparison.Ordinal);
        Assert.Contains("<p>Kept</p>", message.HtmlBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_sender_sends_the_due_emails_over_smtp_and_then_drops_their_bodies()
    {
        await using var smtp = new FakeSmtpServer();
        await using var host = EmailHost(smtp.Port);
        var now = Api.Time.GetUtcNow();
        await Api.SaveAsync(
            Queued("first@example.test", "First", now.AddMinutes(-1)),
            Queued("second@example.test", "Second", now),
            Queued("later@example.test", "Later", now.AddSeconds(1)));

        Assert.Equal(2, await SendDueAsync(host));

        Assert.Equal(
            ["First", "Second"],
            smtp.Received.Select(r => r.Message.Subject).Order(StringComparer.Ordinal));
        var first = smtp.Received.Single(r => r.Message.Subject == "First").Message;
        Assert.Equal("\"Mimic Hire\" <no-reply@mimic-hire.example>", first.From.ToString());
        Assert.Equal("first@example.test", first.To.ToString());
        Assert.Contains("First", first.TextBody, StringComparison.Ordinal);
        Assert.Contains("<p>First</p>", first.HtmlBody, StringComparison.Ordinal);

        var messages = await MessagesAsync();
        Assert.All(messages.Where(m => m.Subject != "Later"), m => Assert.Equal(
            (now, (DateTimeOffset?)null, (string?)null, (string?)null, 0, (string?)null),
            (m.SentAt, m.NextAttemptAt, m.TextBody, m.HtmlBody, m.Attempts, m.LastError)));
        var later = messages.Single(m => m.Subject == "Later");
        Assert.Equal((null, now.AddSeconds(1)), (later.SentAt, later.NextAttemptAt));
        Assert.NotNull(later.TextBody);
    }

    [Fact]
    public async Task A_server_that_wants_a_login_gets_the_configured_one()
    {
        await using var smtp = new FakeSmtpServer { RequireLogin = ("mailer", "s3cret") };
        await using var host = EmailHost(smtp.Port, user: "mailer", password: "s3cret");
        await Api.SaveAsync(Queued(Recipient, "Welcome", Api.Time.GetUtcNow()));

        Assert.Equal(1, await SendDueAsync(host));

        Assert.Equal("Welcome", Assert.Single(smtp.Received).Message.Subject);
        Assert.NotNull(Assert.Single(await MessagesAsync()).SentAt);
    }

    [Fact]
    public async Task A_wrong_login_fails_the_send_and_the_error_does_not_hold_the_password()
    {
        await using var smtp = new FakeSmtpServer { RequireLogin = ("mailer", "s3cret") };
        await using var host = EmailHost(smtp.Port, user: "mailer", password: "wrong-password");
        await Api.SaveAsync(Queued(Recipient, "Welcome", Api.Time.GetUtcNow()));

        Assert.Equal(1, await SendDueAsync(host));

        var message = Assert.Single(await MessagesAsync());
        Assert.Empty(smtp.Received);
        Assert.Equal((null, 1), (message.SentAt, message.Attempts));
        Assert.NotNull(message.LastError);
        Assert.DoesNotContain("wrong-password", message.LastError, StringComparison.Ordinal);
        Assert.DoesNotContain("s3cret", message.LastError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_server_that_wants_a_login_refuses_an_email_sent_without_one()
    {
        await using var smtp = new FakeSmtpServer { RequireLogin = ("mailer", "s3cret") };
        await using var host = EmailHost(smtp.Port);
        await Api.SaveAsync(Queued(Recipient, "Welcome", Api.Time.GetUtcNow()));

        Assert.Equal(1, await SendDueAsync(host));

        Assert.Empty(smtp.Received);
        Assert.Equal(1, Assert.Single(await MessagesAsync()).Attempts);
    }

    [Fact]
    public async Task A_failed_send_is_tried_again_after_1_minute_doubling_to_1_hour_and_given_up_after_10_tries()
    {
        var transport = new FailingTransport();
        await using var host = Api.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => services.AddSingleton<IEmailTransport>(transport)));
        await Api.SaveAsync(Queued(Recipient, "Welcome", Api.Time.GetUtcNow()));
        var waits = new List<double>();

        for (var attempt = 1; attempt < EmailSender.MaxAttempts; attempt++)
        {
            var sentAt = Api.Time.GetUtcNow();
            Assert.Equal(1, await SendDueAsync(host));
            var message = Assert.Single(await MessagesAsync());
            Assert.Equal(attempt, message.Attempts);
            Assert.NotNull(message.NextAttemptAt);
            waits.Add((message.NextAttemptAt.Value - sentAt).TotalMinutes);

            // Not due a moment early.
            Api.Time.SetUtcNow(message.NextAttemptAt.Value.AddSeconds(-1));
            Assert.Equal(0, await SendDueAsync(host));
            Api.Time.SetUtcNow(message.NextAttemptAt.Value);
        }

        Assert.Equal([1, 2, 4, 8, 16, 32, 60, 60, 60], waits);
        Assert.Equal(1, await SendDueAsync(host));
        Assert.Equal(EmailSender.MaxAttempts, transport.Calls);

        var givenUp = Assert.Single(await MessagesAsync());
        Assert.Equal(
            (EmailSender.MaxAttempts, (DateTimeOffset?)null, (DateTimeOffset?)null, (string?)null, (string?)null),
            (givenUp.Attempts, givenUp.NextAttemptAt, givenUp.SentAt, givenUp.TextBody, givenUp.HtmlBody));
        // The error is kept, cut to the column's length.
        Assert.Equal(500, givenUp.LastError?.Length);
        Assert.StartsWith("InvalidOperationException: The server is down.", givenUp.LastError, StringComparison.Ordinal);
        Assert.Equal(0, await SendDueAsync(host));
    }

    [Fact]
    public async Task An_smtp_server_that_cannot_be_reached_is_tried_again_later()
    {
        await using var host = EmailHost(FakeSmtpServer.ClosedPort());
        await Api.SaveAsync(Queued(Recipient, "Welcome", Api.Time.GetUtcNow()));

        Assert.Equal(1, await SendDueAsync(host));

        var message = Assert.Single(await MessagesAsync());
        Assert.Equal((1, Api.Time.GetUtcNow().AddMinutes(1)), (message.Attempts, message.NextAttemptAt));
        Assert.NotNull(message.LastError);
        Assert.NotNull(message.TextBody);
    }

    [Fact]
    public async Task A_recipient_the_server_refuses_is_tried_again_later()
    {
        await using var smtp = new FakeSmtpServer { RefuseRecipients = true };
        await using var host = EmailHost(smtp.Port);
        await Api.SaveAsync(Queued(Recipient, "Welcome", Api.Time.GetUtcNow()));

        Assert.Equal(1, await SendDueAsync(host));

        var message = Assert.Single(await MessagesAsync());
        Assert.Equal((1, (DateTimeOffset?)null), (message.Attempts, message.SentAt));
        Assert.Contains("No such mailbox", message.LastError, StringComparison.Ordinal);
        Assert.Empty(smtp.Received);
    }

    [Fact]
    public async Task Each_send_is_traced_with_its_purpose_and_try_but_never_its_recipient()
    {
        await using var smtp = new FakeSmtpServer();
        await using var host = EmailHost(smtp.Port);
        await Api.SaveAsync(Queued(Recipient, "Welcome", Api.Time.GetUtcNow(), purpose: "ConfirmEmail"));
        var spans = new List<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == TelemetrySetup.Jobs.Name,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = span =>
            {
                lock (spans)
                {
                    spans.Add(span);
                }
            },
        };
        ActivitySource.AddActivityListener(listener);

        await SendDueAsync(host);

        Activity span;
        lock (spans)
        {
            span = Assert.Single(spans, s => s.OperationName == "Send email");
        }

        Assert.Equal("ConfirmEmail", span.GetTagItem("email.purpose"));
        Assert.Equal(1, span.GetTagItem("email.attempt"));
        Assert.DoesNotContain(span.TagObjects, tag => tag.Value?.ToString()?.Contains(Recipient, StringComparison.OrdinalIgnoreCase) == true);
    }

    [Fact]
    public async Task Emails_sent_or_given_up_more_than_30_days_ago_are_deleted()
    {
        var now = Api.Time.GetUtcNow();
        var old = now - EmailSender.KeepFor - TimeSpan.FromMinutes(1);
        var recent = now - EmailSender.KeepFor + TimeSpan.FromMinutes(1);
        await Api.SaveAsync(
            Done("Sent long ago", createdAt: old.AddDays(-1), sentAt: old),
            Done("Sent lately", createdAt: old, sentAt: recent),
            Done("Given up long ago", createdAt: old, sentAt: null),
            Queued(Recipient, "Still trying", old.AddDays(-10)));
        await using var host = Api.WithWebHostBuilder(_ => { });

        await using (var scope = host.Services.CreateAsyncScope())
        {
            Assert.Equal(2, await scope.ServiceProvider.GetRequiredService<EmailSender>().DeleteOldAsync(Ct));
        }

        Assert.Equal(
            ["Sent lately", "Still trying"],
            (await MessagesAsync()).Select(m => m.Subject).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("Email:From", "no-reply")]
    [InlineData("Email:From", "Mimic Hire")]
    [InlineData("Email:SiteUrl", "localhost:5190")]
    [InlineData("Email:SiteUrl", "ftp://shop.example")]
    [InlineData("Email:SiteUrl", "https://shop.example/?from=email")]
    [InlineData("Email:SmtpPort", "0")]
    public void An_invalid_sender_site_or_port_stops_the_api_starting(string key, string value)
    {
        using var host = Api.WithWebHostBuilder(builder => builder.UseSetting(key, value));

        Assert.Throws<OptionsValidationException>(() => host.Server);
    }

    private static EmailContent Content(string subject) => new EmailBuilder(subject).Paragraph(subject).Build();

    private static EmailMessage Queued(string to, string subject, DateTimeOffset due, string purpose = "Test")
    {
        var content = Content(subject);
        return new EmailMessage
        {
            To = to,
            Subject = content.Subject,
            TextBody = content.Text,
            HtmlBody = content.Html,
            Purpose = purpose,
            CreatedAt = due,
            NextAttemptAt = due,
        };
    }

    private static EmailMessage Done(string subject, DateTimeOffset createdAt, DateTimeOffset? sentAt) => new()
    {
        To = Recipient,
        Subject = subject,
        Purpose = "Test",
        CreatedAt = createdAt,
        SentAt = sentAt,
        Attempts = sentAt is null ? EmailSender.MaxAttempts : 0,
    };

    /// <summary>The API with an SMTP server at <paramref name="port"/> on this machine. It runs no background job (ApiFactory), so each test sends by hand.</summary>
    private WebApplicationFactory<Program> EmailHost(int port, string user = "", string password = "") => Api.WithWebHostBuilder(builder =>
    {
        builder.UseSetting("Email:SmtpHost", "127.0.0.1");
        builder.UseSetting("Email:SmtpPort", port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        builder.UseSetting("Email:SmtpUser", user);
        builder.UseSetting("Email:SmtpPassword", password);
    });

    private async Task<int> SendDueAsync(WebApplicationFactory<Program> host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<EmailSender>().SendDueAsync(Ct);
    }

    private Task<List<EmailMessage>> MessagesAsync() =>
        Api.QueryAsync(db => db.Set<EmailMessage>().AsNoTracking().OrderBy(m => m.Id).ToListAsync(Ct));

    /// <summary>A transport whose server is always down, with an error longer than the column.</summary>
    private sealed class FailingTransport : IEmailTransport
    {
        private int _calls;

        public int Calls => _calls;

        public Task SendAsync(OutgoingEmail email, CancellationToken ct)
        {
            Interlocked.Increment(ref _calls);
            throw new InvalidOperationException("The server is down. " + new string('x', 1_000));
        }
    }
}
