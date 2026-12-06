using RentalMimic.Api.Modules.Branches;

namespace RentalMimic.IntegrationTests.Infrastructure;

/// <summary>Opening hours and closures written straight to the database.</summary>
public static class AvailabilityTestData
{
    public static readonly TimeOnly WeekdayOpens = new(7, 0);
    public static readonly TimeOnly WeekdayCloses = new(17, 0);

    /// <summary>Monday to Friday 07:00 to 17:00 and Saturday 08:00 to 12:00; closed on Sunday.</summary>
    public static async Task OpenAsync(this ApiFactory api, Branch branch)
    {
        var weekdays = new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday };
        await api.SaveAsync(
        [
            .. weekdays.Select(day => new BranchOpeningHours
            {
                BranchId = branch.Id, DayOfWeek = day, OpensAt = WeekdayOpens, ClosesAt = WeekdayCloses,
            }),
            new BranchOpeningHours { BranchId = branch.Id, DayOfWeek = DayOfWeek.Saturday, OpensAt = new(8, 0), ClosesAt = new(12, 0) },
        ]);
    }

    public static Task CloseAsync(this ApiFactory api, Branch branch, DateOnly date, string reason) =>
        api.SaveAsync(new BranchClosure { BranchId = branch.Id, Date = date, Reason = reason });
}
