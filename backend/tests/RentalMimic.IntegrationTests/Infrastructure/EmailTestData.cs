using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Email;

namespace RentalMimic.IntegrationTests.Infrastructure;

/// <summary>
/// The emails in the outbox, as the tests read them: no SMTP host is set in the tests, so every
/// queued email waits there (M12).
/// </summary>
public static partial class EmailTestData
{
    public static Task<List<EmailMessage>> EmailsAsync(this ApiFactory api) =>
        api.QueryAsync(db => db.Set<EmailMessage>().AsNoTracking().OrderBy(m => m.Id).ToListAsync(TestContext.Current.CancellationToken));

    /// <summary>The one link in <paramref name="email"/>'s plain text body, which must be the same in the HTML body.</summary>
    public static Uri LinkIn(EmailMessage email)
    {
        var link = Assert.Single(Links().Matches(email.TextBody ?? string.Empty)).Value;
        Assert.Contains($"href=\"{System.Net.WebUtility.HtmlEncode(link)}\"", email.HtmlBody, StringComparison.Ordinal);
        return new Uri(link);
    }

    /// <summary>A value of the query of <paramref name="link"/>.</summary>
    public static string QueryValue(Uri link, string name) =>
        Assert.Single(QueryHelpers.ParseQuery(link.Query)[name]) ?? string.Empty;

    [GeneratedRegex(@"https?://\S+")]
    private static partial Regex Links();
}
