using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;

namespace RentalMimic.Api.Infrastructure;

/// <summary>
/// The names in the storefront's URLs (M11): lower-case letters and digits with single hyphens
/// between them, at most <see cref="MaxLength"/> characters, such as <c>mini-excavators</c>.
/// Categories, products and branches each have one, unique within their table.
/// </summary>
public static class Slugs
{
    public const int MaxLength = 60;

    public const string Rule = "Use lower-case letters and digits with single hyphens between them, such as mini-excavators.";

    /// <summary>What a slug made from text that has no letters or digits is.</summary>
    public const string Fallback = "item";

    public static bool IsValid(string? slug)
    {
        if (string.IsNullOrEmpty(slug) || slug.Length > MaxLength || slug[0] == '-' || slug[^1] == '-')
        {
            return false;
        }

        for (var i = 0; i < slug.Length; i++)
        {
            var c = slug[i];
            var allowed = c is >= 'a' and <= 'z' or >= '0' and <= '9' || (c == '-' && slug[i - 1] != '-');
            if (!allowed)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// A slug made from a name: accents dropped, letters lowered, every run of other characters
    /// made one hyphen, and cut at a hyphen to fit. "1.7 t Mini Excavator" gives
    /// <c>1-7-t-mini-excavator</c>.
    /// </summary>
    public static string From(string text)
    {
        var slug = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            var lower = char.ToLowerInvariant(c);
            if (lower is >= 'a' and <= 'z' or >= '0' and <= '9')
            {
                slug.Append(lower);
            }
            else if (slug.Length > 0 && slug[^1] != '-')
            {
                slug.Append('-');
            }
        }

        var result = Fit(slug.ToString().TrimEnd('-'), MaxLength);
        return result.Length == 0 ? Fallback : result;
    }

    /// <summary>The slug with <c>-n</c> after it, cut first if both would not fit.</summary>
    public static string WithNumber(string slug, int number)
    {
        var suffix = "-" + number.ToString(CultureInfo.InvariantCulture);
        return Fit(slug, MaxLength - suffix.Length) + suffix;
    }

    /// <summary>
    /// <paramref name="wanted"/> if no row in <paramref name="slugs"/> has it, otherwise the first
    /// of <c>wanted-2</c>, <c>wanted-3</c> and so on that is free. A race can still take it before
    /// the save; the unique index then refuses the second save.
    /// </summary>
    public static async Task<string> FirstFreeAsync(IQueryable<string> slugs, string wanted, CancellationToken ct)
    {
        var taken = (await slugs.Where(s => s == wanted || s.StartsWith(wanted + "-")).ToListAsync(ct))
            .ToHashSet(StringComparer.Ordinal);
        while (true)
        {
            // A long slug is cut before its number, so its candidates may fall outside the read above.
            var candidate = FirstFree(taken, wanted);
            if (candidate.StartsWith(wanted, StringComparison.Ordinal) || !await slugs.AnyAsync(s => s == candidate, ct))
            {
                return candidate;
            }

            taken.Add(candidate);
        }
    }

    /// <summary>The same choice as <see cref="FirstFreeAsync"/>, from slugs already in hand.</summary>
    public static string FirstFree(IReadOnlySet<string> taken, string wanted)
    {
        if (!taken.Contains(wanted))
        {
            return wanted;
        }

        for (var number = 2; ; number++)
        {
            var candidate = WithNumber(wanted, number);
            if (!taken.Contains(candidate))
            {
                return candidate;
            }
        }
    }

    /// <summary>At most <paramref name="length"/> characters, cut at the last hyphen that fits when there is one.</summary>
    private static string Fit(string slug, int length)
    {
        if (slug.Length <= length)
        {
            return slug;
        }

        var cut = slug[..length];
        if (slug[length] == '-')
        {
            return cut;
        }

        var hyphen = cut.LastIndexOf('-');
        return (hyphen > 0 ? cut[..hyphen] : cut).TrimEnd('-');
    }
}
