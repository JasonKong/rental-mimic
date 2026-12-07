using FluentValidation.TestHelper;
using RentalMimic.Api.Modules.Branches;

namespace RentalMimic.UnitTests.Branches;

public sealed class BranchRulesTests
{
    [Theory]
    [InlineData("AKL01", true)]
    [InlineData("SYD99", true)]
    [InlineData("akl01", false)]
    [InlineData("AKL1", false)]
    [InlineData("AKL001", false)]
    [InlineData("AK101", false)]
    [InlineData("AKL01\n", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Branch_codes_are_three_capitals_and_two_digits(string? code, bool valid)
    {
        Assert.Equal(valid, BranchRules.IsBranchCode(code));
    }

    [Theory]
    [InlineData("NTH", true)]
    [InlineData("nth", false)]
    [InlineData("NTHS", false)]
    [InlineData("NT", false)]
    [InlineData("NTH\n", false)]
    public void Region_codes_are_three_capitals(string code, bool valid)
    {
        Assert.Equal(valid, BranchRules.IsRegionCode(code));
    }

    [Fact]
    public void Time_zones_found_first_in_another_case_do_not_change_the_answer()
    {
        // On a file system that ignores case, as macOS's does, this finds the zone, and .NET keeps
        // this spelling for every later lookup of it. No other test looks this zone up.
        TimeZoneInfo.TryFindSystemTimeZoneById("atlantic/stanley", out _);

        Assert.True(BranchRules.IsIanaTimeZone("Atlantic/Stanley"));
        Assert.False(BranchRules.IsIanaTimeZone("atlantic/stanley"));
    }

    [Theory]
    [InlineData("Pacific/Auckland", true)]
    [InlineData("Australia/Sydney", true)]
    [InlineData("Etc/UTC", true)]
    [InlineData("New Zealand Standard Time", false)]
    [InlineData("pacific/auckland", false)]
    [InlineData("Mars/Olympus_Mons", false)]
    [InlineData(" ", false)]
    [InlineData(null, false)]
    public void Time_zones_must_be_iana_names_written_exactly(string? id, bool valid)
    {
        Assert.Equal(valid, BranchRules.IsIanaTimeZone(id));
    }

    [Fact]
    public void A_week_with_valid_days_passes()
    {
        var week = new WeekHours(
        [
            new DayHours(DayOfWeek.Monday, new TimeOnly(7, 0), new TimeOnly(17, 0)),
            new DayHours(DayOfWeek.Saturday, new TimeOnly(8, 0), new TimeOnly(12, 0)),
        ]);

        new WeekHoursValidator().TestValidate(week).ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void An_empty_week_is_a_branch_that_is_always_closed()
    {
        new WeekHoursValidator().TestValidate(new WeekHours([])).ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void A_day_that_closes_before_it_opens_fails_on_its_closing_time()
    {
        var week = new WeekHours([new DayHours(DayOfWeek.Monday, new TimeOnly(17, 0), new TimeOnly(7, 0))]);

        new WeekHoursValidator().TestValidate(week).ShouldHaveValidationErrorFor("Days[0].ClosesAt");
    }

    [Theory]
    [InlineData("2027-03-01T10:59:00Z", "Pacific/Auckland", "2027-03-01")]
    [InlineData("2027-03-01T11:00:00Z", "Pacific/Auckland", "2027-03-02")]
    [InlineData("2027-07-01T11:59:00Z", "Pacific/Auckland", "2027-07-01")]
    [InlineData("2027-07-01T12:00:00Z", "Pacific/Auckland", "2027-07-02")]
    [InlineData("2027-03-01T12:59:00Z", "Australia/Sydney", "2027-03-01")]
    [InlineData("2027-03-01T13:00:00Z", "Australia/Sydney", "2027-03-02")]
    public void The_local_date_follows_the_branch_zone_and_daylight_saving(string instant, string zone, string expected)
    {
        var at = DateTimeOffset.Parse(instant, System.Globalization.CultureInfo.InvariantCulture);

        Assert.Equal(DateOnly.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), BranchRules.LocalDate(at, zone));
    }
}
