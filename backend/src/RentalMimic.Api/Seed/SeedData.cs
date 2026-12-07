using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Modules.Branches;

namespace RentalMimic.Api.Seed;

/// <summary>
/// The made-up company for development and demos. Only the city names are real; the streets,
/// the phone numbers (all in a 000 exchange) and the people are invented, and the emails use
/// the reserved <c>example.test</c> domain.
/// </summary>
public static class SeedData
{
    public sealed record RegionSeed(string Code, string Name, Currency Currency, decimal TaxRate);

    public sealed record BranchSeed(
        string Code,
        string Name,
        string RegionCode,
        string TimeZoneId,
        string AddressLine,
        string City,
        string Postcode,
        string Phone,
        TimeOnly WeekdaysOpen,
        TimeOnly WeekdaysClose);

    /// <summary>A closure for one branch, or for every branch of a region when <c>BranchCode</c> is null.</summary>
    public sealed record ClosureSeed(string RegionCode, string? BranchCode, DateOnly Date, string Reason);

    /// <summary>
    /// A seeded user. <paramref name="IsActive"/> false seeds a user who has left;
    /// <paramref name="AuthenticatorKey"/> turns on two-factor sign-in with that key (base32).
    /// </summary>
    public sealed record UserSeed(
        string Email,
        string DisplayName,
        UserRole Role,
        string? RegionCode = null,
        string? BranchCode = null,
        bool IsActive = true,
        string? AuthenticatorKey = null);

    public static readonly IReadOnlyList<RegionSeed> Regions =
    [
        new("NTH", "North", Currency.NZD, 0.15m),
        new("CEN", "Central", Currency.NZD, 0.15m),
        new("STH", "South", Currency.NZD, 0.15m),
        new("AUS", "Australia", Currency.AUD, 0.10m),
    ];

    private static readonly TimeOnly SevenAm = new(7, 0);
    private static readonly TimeOnly HalfPastSixAm = new(6, 30);
    private static readonly TimeOnly FivePm = new(17, 0);
    private static readonly TimeOnly HalfPastFivePm = new(17, 30);

    public static readonly IReadOnlyList<BranchSeed> Branches =
    [
        new("AKL01", "Auckland", "NTH", "Pacific/Auckland", "14 Depot Lane", "Auckland", "1010", "09 000 0101", HalfPastSixAm, HalfPastFivePm),
        new("HLZ01", "Hamilton", "NTH", "Pacific/Auckland", "3 Gantry Street", "Hamilton", "3204", "07 000 0102", SevenAm, FivePm),
        new("WLG01", "Wellington", "CEN", "Pacific/Auckland", "27 Forklift Road", "Wellington", "6011", "04 000 0103", SevenAm, FivePm),
        new("PMR01", "Palmerston North", "CEN", "Pacific/Auckland", "8 Scaffold Place", "Palmerston North", "4410", "06 000 0104", SevenAm, FivePm),
        new("CHC01", "Christchurch", "STH", "Pacific/Auckland", "61 Trench Avenue", "Christchurch", "8011", "03 000 0105", SevenAm, FivePm),
        new("DUD01", "Dunedin", "STH", "Pacific/Auckland", "5 Hoist Street", "Dunedin", "9016", "03 000 0106", SevenAm, FivePm),
        new("SYD01", "Sydney", "AUS", "Australia/Sydney", "40 Loader Drive", "Sydney", "2000", "02 9000 0107", HalfPastSixAm, HalfPastFivePm),
    ];

    /// <summary>Every branch opens Saturday morning and is closed on Sunday.</summary>
    public static readonly (TimeOnly Opens, TimeOnly Closes) Saturday = (new(8, 0), new(12, 0));

    public static readonly IReadOnlyList<ClosureSeed> Closures =
    [
        new("NTH", null, new(2026, 12, 25), "Christmas Day"),
        new("NTH", null, new(2027, 1, 1), "New Year's Day"),
        new("NTH", "AKL01", new(2027, 3, 5), "Stocktake"),
        new("CEN", null, new(2026, 12, 25), "Christmas Day"),
        new("CEN", null, new(2027, 1, 1), "New Year's Day"),
        new("CEN", "WLG01", new(2027, 2, 19), "Staff training day"),
        new("STH", null, new(2026, 12, 25), "Christmas Day"),
        new("STH", null, new(2027, 1, 1), "New Year's Day"),
        new("STH", "DUD01", new(2027, 4, 9), "Yard resurfacing"),
        new("AUS", null, new(2026, 12, 25), "Christmas Day"),
        new("AUS", null, new(2027, 1, 26), "Australia Day"),
        new("AUS", "SYD01", new(2027, 3, 12), "Stocktake"),
    ];

    /// <summary>The admin, who is recorded as having made the seeded asset status changes.</summary>
    public const string AdminEmail = "admin@example.test";

    /// <summary>A staff member at Auckland who signs in with a code from an authenticator app (M10).</summary>
    public const string ShiftLeadEmail = "akl.lead@example.test";

    /// <summary>
    /// The shift lead's authenticator key. It is fixed, and public like the demo password, so the
    /// end-to-end test can compute codes and a visitor can add the account to an authenticator app.
    /// </summary>
    public const string ShiftLeadAuthenticatorKey = "SFW7NTZFHB5ITCQFLDQYNONHDX5BTK5D";

    /// <summary>A staff member who has left Auckland: disabled, so they cannot sign in (M10).</summary>
    public const string FormerStaffEmail = "akl.former@example.test";

    public static readonly IReadOnlyList<UserSeed> Users =
    [
        new(AdminEmail, "Avery Admin", UserRole.Admin),
        new("north.manager@example.test", "Noa North", UserRole.RegionManager, RegionCode: "NTH"),
        new("central.manager@example.test", "Cam Central", UserRole.RegionManager, RegionCode: "CEN"),
        new("south.manager@example.test", "Sol South", UserRole.RegionManager, RegionCode: "STH"),
        new("aus.manager@example.test", "Ari Australia", UserRole.RegionManager, RegionCode: "AUS"),
        new("akl.staff@example.test", "Sam Auckland", UserRole.Staff, BranchCode: "AKL01"),
        new("hlz.staff@example.test", "Hana Hamilton", UserRole.Staff, BranchCode: "HLZ01"),
        new("wlg.staff@example.test", "Wes Wellington", UserRole.Staff, BranchCode: "WLG01"),
        new("pmr.staff@example.test", "Pat Palmerston", UserRole.Staff, BranchCode: "PMR01"),
        new("chc.staff@example.test", "Chris Christchurch", UserRole.Staff, BranchCode: "CHC01"),
        new("dud.staff@example.test", "Dana Dunedin", UserRole.Staff, BranchCode: "DUD01"),
        new("syd.staff@example.test", "Syd Sydney", UserRole.Staff, BranchCode: "SYD01"),
        new(ShiftLeadEmail, "Kiri Auckland", UserRole.Staff, BranchCode: "AKL01", AuthenticatorKey: ShiftLeadAuthenticatorKey),
        new(FormerStaffEmail, "Riley Auckland", UserRole.Staff, BranchCode: "AKL01", IsActive: false),
    ];
}
