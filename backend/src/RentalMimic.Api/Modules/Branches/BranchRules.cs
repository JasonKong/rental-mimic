using System.Text.RegularExpressions;

namespace RentalMimic.Api.Modules.Branches;

/// <summary>The branch and region rules that need no database.</summary>
public static partial class BranchRules
{
    /// <summary>The longest range the calendar endpoint returns, in days.</summary>
    public const int MaxCalendarDays = 366;

    public static bool IsBranchCode(string? code) => code is not null && BranchCodePattern().IsMatch(code);

    public static bool IsRegionCode(string? code) => code is not null && RegionCodePattern().IsMatch(code);

    /// <summary>
    /// An IANA zone this machine knows, such as <c>Pacific/Auckland</c>. A Windows name such as
    /// <c>New Zealand Standard Time</c> is refused even where .NET can convert it.
    /// </summary>
    public static bool IsIanaTimeZone(string? id) =>
        !string.IsNullOrWhiteSpace(id)
        && TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone)
        && zone.HasIanaId
        && string.Equals(zone.Id, id, StringComparison.Ordinal);

    /// <summary>The calendar date at <paramref name="instant"/> in the branch's time zone, such as "today".</summary>
    public static DateOnly LocalDate(DateTimeOffset instant, string timeZoneId) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, TimeZoneInfo.FindSystemTimeZoneById(timeZoneId)).DateTime);

    /// <summary>Opening times are whole minutes; the database keeps no seconds.</summary>
    public static bool IsWholeMinute(TimeOnly time) => time.Second == 0 && time.Millisecond == 0 && time.Microsecond == 0;

    [GeneratedRegex("^[A-Z]{3}[0-9]{2}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex BranchCodePattern();

    [GeneratedRegex("^[A-Z]{3}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex RegionCodePattern();
}
