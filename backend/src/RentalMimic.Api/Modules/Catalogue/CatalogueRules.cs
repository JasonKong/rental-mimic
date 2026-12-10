using System.Text.RegularExpressions;

namespace RentalMimic.Api.Modules.Catalogue;

/// <summary>What happens when someone asks to move an asset to a status.</summary>
public enum StatusChangeCheck
{
    Allowed,

    /// <summary>The asset already has that status.</summary>
    Unchanged,

    /// <summary>The asset is retired, and <c>Retired</c> is final.</summary>
    Final,

    /// <summary>A unit goes under repair, and comes back, through repairs (M20), not by a status change.</summary>
    UseRepairs,
}

/// <summary>The catalogue rules that need no database.</summary>
public static partial class CatalogueRules
{
    /// <summary>
    /// The longest turnaround, a week. A unit returned late is blocked for its turnaround after
    /// it came back, so the branch board looks no further back than this for late returns.
    /// </summary>
    public const int MaxTurnaroundMinutes = 7 * 24 * 60;

    /// <summary>The longest service schedule (M19), in days.</summary>
    public const int MaxServiceIntervalDays = 730;

    /// <summary>A service takes one day unless the product says otherwise (M19).</summary>
    public const int DefaultServiceMinutes = 24 * 60;

    /// <summary>The longest a service of one unit may take (M19): a week, as for the turnaround.</summary>
    public const int MaxServiceMinutes = 7 * 24 * 60;

    /// <summary>A product's pictures (M11): at most eight, each at most 2 MB, with alt text of at most 200 characters.</summary>
    public const int MaxImagesPerProduct = 8;

    public const int MaxImageBytes = 2 * 1024 * 1024;

    public const int MaxAltTextLength = 200;

    /// <summary>The longest side an image may have, in pixels: a phone photo fits, a poster does not.</summary>
    public const int MaxImageSide = 8000;

    /// <summary>Like <c>EXC-17</c>: capital letters and digits, with single hyphens between them, up to 20 characters.</summary>
    public static bool IsSku(string? sku) => sku is { Length: <= 20 } && SkuPattern().IsMatch(sku);

    /// <summary>Like <c>EXC-0042</c>: three capital letters, a hyphen and four digits.</summary>
    public static bool IsAssetTag(string? tag) => tag is not null && AssetTagPattern().IsMatch(tag);

    /// <summary>
    /// <c>Retired</c> is final; a move to or from <c>UnderRepair</c> is made by a repair; any other
    /// change to a different status is allowed.
    /// </summary>
    public static StatusChangeCheck CheckStatusChange(AssetStatus from, AssetStatus to) =>
        from == AssetStatus.Retired ? StatusChangeCheck.Final
        : from == AssetStatus.UnderRepair || to == AssetStatus.UnderRepair ? StatusChangeCheck.UseRepairs
        : from == to ? StatusChangeCheck.Unchanged
        : StatusChangeCheck.Allowed;

    [GeneratedRegex("^[A-Z0-9]+(-[A-Z0-9]+)*\\z", RegexOptions.CultureInvariant)]
    private static partial Regex SkuPattern();

    [GeneratedRegex("^[A-Z]{3}-[0-9]{4}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex AssetTagPattern();
}
