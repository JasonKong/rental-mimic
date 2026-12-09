using System.Collections.Frozen;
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
    /// An IANA zone this machine knows, written exactly, such as <c>Pacific/Auckland</c>. A Windows
    /// name such as <c>New Zealand Standard Time</c> is refused even where .NET can convert it.
    /// </summary>
    /// <remarks>
    /// A zone the machine lists by its IANA name, as Linux and macOS do, must be written as listed.
    /// Looking it up is not enough there: on a file system that ignores case, as macOS's does, .NET
    /// also finds <c>pacific/auckland</c>, and keeps whichever spelling it found first for both. Other
    /// names, such as the aliases <c>Etc/UTC</c> and <c>Asia/Calcutta</c>, are looked up.
    /// </remarks>
    public static bool IsIanaTimeZone(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return false;
        }

        if (ListedIanaZones.Value.TryGetValue(id, out var listed))
        {
            return string.Equals(listed, id, StringComparison.Ordinal);
        }

        return TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone)
            && zone.HasIanaId
            && string.Equals(zone.Id, id, StringComparison.Ordinal);
    }

    private static readonly Lazy<FrozenSet<string>> ListedIanaZones = new(ListIanaZones);

    /// <summary>
    /// The zones' names as the machine's zone database spells them. Where it is a folder of files
    /// (Linux and macOS), the names come from the files themselves: the ids .NET holds are not used,
    /// since on a file system that ignores case .NET keeps the spelling it was first asked for.
    /// Elsewhere they come from the ids .NET lists.
    /// </summary>
    private static FrozenSet<string> ListIanaZones()
    {
        var folder = Environment.GetEnvironmentVariable("TZDIR");
        folder = string.IsNullOrEmpty(folder) ? "/usr/share/zoneinfo" : folder;
        IEnumerable<string> names = Directory.Exists(folder) ? NamesOnDisk(folder) : [];

        var fromDisk = names.ToList();
        if (fromDisk.Count > 0)
        {
            return fromDisk.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
        }

        return TimeZoneInfo.GetSystemTimeZones()
            .Where(zone => zone.HasIanaId)
            .Select(zone => zone.Id)
            .ToFrozenSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The files of the zone folder that are zones: no extension, not under <c>posix</c> or
    /// <c>right</c> (copies of the same zones), and ones .NET can read as a zone with an IANA name.
    /// </summary>
    private static IEnumerable<string> NamesOnDisk(string folder)
    {
        foreach (var path in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            var name = Path.GetRelativePath(folder, path).Replace('\\', '/');
            if (name.StartsWith("posix/", StringComparison.Ordinal)
                || name.StartsWith("right/", StringComparison.Ordinal)
                || Path.GetFileName(name).Contains('.', StringComparison.Ordinal)
                || Path.GetFileName(name).StartsWith('+'))
            {
                continue;
            }

            if (TimeZoneInfo.TryFindSystemTimeZoneById(name, out var zone) && zone.HasIanaId)
            {
                yield return name;
            }
        }
    }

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
