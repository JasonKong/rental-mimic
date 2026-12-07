using FluentValidation;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Seed;

namespace RentalMimic.UnitTests.Seed;

/// <summary>The seed passes the same rules as data entered through the API.</summary>
public sealed class SeedDataTests
{
    [Fact]
    public void Regions_pass_the_region_rules_and_have_unique_codes()
    {
        var validator = new CreateRegionRequestValidator();
        foreach (var region in SeedData.Regions)
        {
            AssertValid(validator, new CreateRegionRequest(region.Code, region.Name, region.Currency, region.TaxRate));
        }

        Assert.Equal(SeedData.Regions.Count, SeedData.Regions.Select(r => r.Code).Distinct().Count());
    }

    [Fact]
    public void Branches_pass_the_branch_rules_and_have_unique_codes_in_known_regions()
    {
        var validator = new CreateBranchRequestValidator();
        foreach (var b in SeedData.Branches)
        {
            AssertValid(validator, new CreateBranchRequest(b.Code, b.Name, 1, b.TimeZoneId, b.AddressLine, b.City, b.Postcode, b.Phone));
            Assert.Contains(SeedData.Regions, r => r.Code == b.RegionCode);
        }

        Assert.Equal(SeedData.Branches.Count, SeedData.Branches.Select(b => b.Code).Distinct().Count());
    }

    [Fact]
    public void Every_branch_has_a_valid_week()
    {
        var validator = new WeekHoursValidator();
        foreach (var b in SeedData.Branches)
        {
            var week = new WeekHours(
            [
                .. new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday }
                    .Select(day => new DayHours(day, b.WeekdaysOpen, b.WeekdaysClose)),
                new DayHours(DayOfWeek.Saturday, SeedData.Saturday.Opens, SeedData.Saturday.Closes),
            ]);
            AssertValid(validator, week);
        }
    }

    [Fact]
    public void Closures_are_valid_fall_on_open_days_and_never_repeat_a_branch_date()
    {
        var validator = new ClosureRequestValidator();
        var perBranch = new List<(string Branch, DateOnly Date)>();
        foreach (var closure in SeedData.Closures)
        {
            AssertValid(validator, new ClosureRequest(closure.Date, closure.Reason));
            Assert.NotEqual(DayOfWeek.Sunday, closure.Date.DayOfWeek);
            var branches = SeedData.Branches
                .Where(b => b.RegionCode == closure.RegionCode && (closure.BranchCode is null || b.Code == closure.BranchCode))
                .ToList();
            Assert.NotEmpty(branches);
            perBranch.AddRange(branches.Select(b => (b.Code, closure.Date)));
        }

        Assert.Equal(perBranch.Count, perBranch.Distinct().Count());
        Assert.All(SeedData.Regions, r => Assert.Contains(SeedData.Closures, c => c.RegionCode == r.Code));
    }

    [Fact]
    public void Users_are_one_admin_a_manager_per_region_and_staff_at_every_branch()
    {
        Assert.All(SeedData.Users, u => Assert.EndsWith("@example.test", u.Email, StringComparison.Ordinal));
        Assert.Equal(SeedData.Users.Count, SeedData.Users.Select(u => u.Email).Distinct().Count());

        var admin = Assert.Single(SeedData.Users, u => u.Role == UserRole.Admin);
        Assert.Equal((null, null), (admin.RegionCode, admin.BranchCode));

        var managers = SeedData.Users.Where(u => u.Role == UserRole.RegionManager).ToList();
        Assert.Equal(SeedData.Regions.Select(r => r.Code).Order(), managers.Select(m => m.RegionCode!).Order());
        Assert.All(managers, m => Assert.Null(m.BranchCode));

        var staff = SeedData.Users.Where(u => u.Role == UserRole.Staff).ToList();
        Assert.Equal(SeedData.Branches.Select(b => b.Code).Order(), staff.Select(s => s.BranchCode!).Distinct().Order());
        Assert.All(staff, s => Assert.Null(s.RegionCode));
    }

    [Fact]
    public void Auckland_also_has_a_shift_lead_with_a_fixed_key_and_a_staff_member_who_has_left()
    {
        var auckland = SeedData.Users.Where(u => u.BranchCode == "AKL01").Select(u => u.Email).Order();

        Assert.Equal(["akl.former@example.test", "akl.lead@example.test", "akl.staff@example.test"], auckland);
        Assert.Equal([SeedData.FormerStaffEmail], SeedData.Users.Where(u => !u.IsActive).Select(u => u.Email));
        Assert.Equal([SeedData.ShiftLeadEmail], SeedData.Users.Where(u => u.AuthenticatorKey is not null).Select(u => u.Email));
        // Base32, as Identity keeps authenticator keys and apps take them: 20 bytes, 32 characters.
        Assert.Matches("^[A-Z2-7]{32}$", SeedData.ShiftLeadAuthenticatorKey);
    }

    private static void AssertValid<T>(IValidator<T> validator, T value)
    {
        var result = validator.Validate(value);
        Assert.True(result.IsValid, $"{value}: {string.Join(" ", result.Errors.Select(e => $"{e.PropertyName}: {e.ErrorMessage}"))}");
    }
}
