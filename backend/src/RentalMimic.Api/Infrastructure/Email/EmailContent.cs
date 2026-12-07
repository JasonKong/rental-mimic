using System.Text;
using System.Text.Encodings.Web;

namespace RentalMimic.Api.Infrastructure.Email;

/// <summary>An email's subject and its two bodies, plain text and HTML.</summary>
public sealed record EmailContent(string Subject, string Text, string Html);

/// <summary>
/// Builds an email from short blocks, paragraphs and links, into both bodies at once. Every value
/// is encoded for HTML, so a name or anything else a visitor typed cannot add markup, and a link
/// must be http or https.
/// </summary>
public sealed class EmailBuilder
{
    public const string Footer = "Mimic Hire is a made-up company in a practice project. Nothing here can be hired.";

    private readonly string _subject;
    private readonly List<(string Text, string? Url)> _blocks = [];

    public EmailBuilder(string subject)
    {
        // A header is one line.
        _subject = subject.ReplaceLineEndings(" ").Trim();
    }

    public EmailBuilder Paragraph(string text)
    {
        _blocks.Add((text, null));
        return this;
    }

    /// <summary>A link on a line of its own, shown as <paramref name="label"/> in HTML and as the address in plain text.</summary>
    public EmailBuilder Link(string label, string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException("An email's link must be an absolute http or https URL.", nameof(url));
        }

        _blocks.Add((label, url));
        return this;
    }

    public EmailContent Build()
    {
        var text = new StringBuilder();
        var html = new StringBuilder();
        var encoder = HtmlEncoder.Default;
        html.Append("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>")
            .Append(encoder.Encode(_subject))
            .Append("</title></head><body style=\"font-family: sans-serif; line-height: 1.5; color: #1f2937;\">");
        foreach (var (content, url) in _blocks)
        {
            if (url is null)
            {
                text.Append(content).Append("\n\n");
                html.Append("<p>").Append(encoder.Encode(content)).Append("</p>");
            }
            else
            {
                text.Append(content).Append(":\n").Append(url).Append("\n\n");
                html.Append("<p><a href=\"").Append(encoder.Encode(url)).Append("\">").Append(encoder.Encode(content)).Append("</a></p>");
            }
        }

        text.Append("-- \n").Append(Footer).Append('\n');
        html.Append("<p style=\"color: #6b7280; font-size: 0.875em;\">").Append(encoder.Encode(Footer)).Append("</p></body></html>");
        return new EmailContent(_subject, text.ToString(), html.ToString());
    }
}
