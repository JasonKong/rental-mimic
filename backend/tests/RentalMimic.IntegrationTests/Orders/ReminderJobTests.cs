using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RentalMimic.Api.Infrastructure.Email;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Shop;
using RentalMimic.IntegrationTests.Infrastructure;

namespace RentalMimic.IntegrationTests.Orders;

/// <summary>
/// The design's M19 reminder job: a reminder is written once for each order and kind, however
/// often the job runs, and only for an order that still needs it.
/// </summary>
public sealed class ReminderJobTests(ApiFactory api) : OrderTestBase(api)
{
    private ReminderJob Job => Api.Services.GetRequiredService<ReminderJob>();

    private Task<List<OrderReminder>> RemindersAsync() =>
        Api.QueryAsync(db => db.Set<OrderReminder>().AsNoTracking().OrderBy(r => r.Id).ToListAsync(Ct));

    private async Task<List<EmailMessage>> ReminderEmailsAsync() =>
        (await Api.EmailsAsync()).Where(m => m.Purpose == ShopEmails.Purposes.Reminder).ToList();

    private async Task<OrderResponse> ReservedForAccountAsync(string pickup = Tomorrow8, string back = Thursday17)
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        return await ConfirmedAsync(staff, await CreateOrderAsync(staff, NewOrder(customerId: Account.Id, pickupAt: pickup, returnAt: back)));
    }

    [Fact]
    public async Task A_reserved_order_picked_up_within_24_hours_gets_one_reminder_in_the_branchs_time()
    {
        var order = await ReservedForAccountAsync();

        Assert.Equal(new ReminderJobRun(1, 0), await Job.RunAsync(Ct));

        var email = Assert.Single(await ReminderEmailsAsync());
        Assert.Equal("accounts@harbour.example", email.To);
        Assert.Contains(order.Number, email.TextBody, StringComparison.Ordinal);
        Assert.Contains("Tue 2 Mar 2027, 8:00 AM", email.TextBody, StringComparison.Ordinal);
        var row = Assert.Single(await RemindersAsync());
        Assert.Equal((order.Id, ReminderKind.PickupTomorrow, Api.Time.GetUtcNow()), (row.OrderId, row.Kind, row.SentAt));

        Assert.Equal(new ReminderJobRun(0, 0), await Job.RunAsync(Ct));
        Api.Time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(new ReminderJobRun(0, 0), await Job.RunAsync(Ct));
        Assert.Single(await ReminderEmailsAsync());
    }

    [Fact]
    public async Task An_order_picked_up_later_waits_until_24_hours_before_its_pickup()
    {
        await ReservedForAccountAsync(pickup: "2027-03-05T08:00", back: "2027-03-08T17:00");

        Assert.Equal(new ReminderJobRun(0, 0), await Job.RunAsync(Ct));

        Api.Time.Advance(TimeSpan.FromHours(50));
        Assert.Equal(new ReminderJobRun(0, 0), await Job.RunAsync(Ct));

        Api.Time.Advance(TimeSpan.FromHours(9));
        Assert.Equal(new ReminderJobRun(1, 0), await Job.RunAsync(Ct));
    }

    [Fact]
    public async Task A_cancelled_order_gets_nothing()
    {
        var order = await ReservedForAccountAsync();
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        using var response = await SendAsync(staff, HttpMethod.Post, $"/api/orders/{order.Id}/cancel", new { reason = "Changed plans" }, IfMatch(order));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));

        Assert.Equal(new ReminderJobRun(0, 0), await Job.RunAsync(Ct));
        Assert.Empty(await RemindersAsync());
    }

    [Fact]
    public async Task A_customer_with_no_email_is_skipped_and_nothing_is_recorded()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        await ConfirmedAsync(staff, await CreateOrderAsync(staff, NewOrder()));

        Assert.Equal(new ReminderJobRun(0, 1), await Job.RunAsync(Ct));

        Assert.Empty(await RemindersAsync());
        Assert.Empty(await ReminderEmailsAsync());
    }

    [Fact]
    public async Task An_order_on_rent_gets_a_return_reminder_a_day_before_and_one_overdue_two_hours_after()
    {
        var reserved = await ReservedForAccountAsync();
        using var tuesday = await LaterAsync(TimeSpan.FromHours(10));
        var onRent = await CheckedOutAsync(tuesday, reserved);
        Assert.Equal(new ReminderJobRun(0, 0), await Job.RunAsync(Ct));

        Api.Time.Advance(TimeSpan.FromHours(34));
        Assert.Equal(new ReminderJobRun(1, 0), await Job.RunAsync(Ct));
        Assert.Equal(new ReminderJobRun(0, 0), await Job.RunAsync(Ct));

        Api.Time.Advance(TimeSpan.FromHours(24));
        Assert.Equal(new ReminderJobRun(0, 0), await Job.RunAsync(Ct));

        Api.Time.Advance(TimeSpan.FromHours(1.5));
        Assert.Equal(new ReminderJobRun(1, 0), await Job.RunAsync(Ct));
        Assert.Equal(
            [ReminderKind.ReturnTomorrow, ReminderKind.ReturnOverdue],
            (await RemindersAsync()).Where(r => r.OrderId == onRent.Id).Select(r => r.Kind));
        var overdue = (await ReminderEmailsAsync()).Last();
        Assert.Contains("has not been returned", overdue.TextBody, StringComparison.Ordinal);
        Assert.DoesNotContain("charge", overdue.TextBody, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Runs_at_the_same_time_send_one_email()
    {
        await ReservedForAccountAsync();

        var runs = await Task.WhenAll(Job.RunAsync(Ct), Job.RunAsync(Ct), Job.RunAsync(Ct));

        Assert.Equal(1, runs.Sum(r => r.Sent));
        Assert.Single(await RemindersAsync());
        Assert.Single(await ReminderEmailsAsync());
    }

    [Fact]
    public async Task An_order_returned_after_its_overdue_mail_is_not_reminded_again()
    {
        var reserved = await ReservedForAccountAsync();
        using var tuesday = await LaterAsync(TimeSpan.FromHours(10));
        var onRent = await CheckedOutAsync(tuesday, reserved);
        Api.Time.Advance(TimeSpan.FromHours(34 + 24 + 1.5));
        await Job.RunAsync(Ct);
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        await CheckedInAsync(staff, onRent);

        Assert.Equal(new ReminderJobRun(0, 0), await Job.RunAsync(Ct));
    }
}
