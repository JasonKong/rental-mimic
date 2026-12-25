using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using RentalMimic.Api.Infrastructure.Email;
using RentalMimic.Api.Infrastructure.Sms;
using RentalMimic.Api.Modules.Customers;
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

    /// <summary>Leaves the walk-in customer with neither an email address nor a phone to text.</summary>
    private Task ForgetPhonesAsync() => Api.QueryAsync(db => db.Set<Customer>().Where(c => c.Email == null)
        .ExecuteUpdateAsync(set => set.SetProperty(c => c.Phone, (string?)null), Ct));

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
    public async Task A_quote_gets_one_reminder_the_day_before_it_lapses_by_email_and_text()
    {
        await Api.QueryAsync(db => db.Set<Customer>().Where(c => c.Id == Account.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(c => c.Phone, "021 555 0100"), Ct));
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var quote = await CreateOrderAsync(staff, NewOrder(customerId: Account.Id, pickupAt: "2027-05-04T08:00", returnAt: "2027-05-06T17:00"));
        Assert.Equal(new ReminderJobRun(0, 0), await Job.RunAsync(Ct));

        Api.Time.Advance(TimeSpan.FromDays(OrderStateMachine.QuoteValidDays - 1));

        Assert.Equal(new ReminderJobRun(1, 0), await Job.RunAsync(Ct));
        Assert.Equal(new ReminderJobRun(0, 0), await Job.RunAsync(Ct));
        Assert.Equal((quote.Id, ReminderKind.QuoteLapsing), (await RemindersAsync()).Select(r => (r.OrderId, r.Kind)).Single());
        Assert.Contains(quote.Number, Assert.Single(await ReminderEmailsAsync()).TextBody, StringComparison.Ordinal);
        var text = Assert.Single(await Api.QueryAsync(db => db.Set<SmsMessage>().AsNoTracking().ToListAsync(Ct)));
        Assert.Equal(("021 555 0100", Api.Time.GetUtcNow()), (text.To, text.SentAt!.Value));
        Assert.Contains(quote.Number, text.Text, StringComparison.Ordinal);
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
        await ForgetPhonesAsync();
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        await ConfirmedAsync(staff, await CreateOrderAsync(staff, NewOrder()));

        Assert.Equal(new ReminderJobRun(0, 1), await Job.RunAsync(Ct));

        Assert.Empty(await RemindersAsync());
        Assert.Empty(await ReminderEmailsAsync());
    }

    [Fact]
    public async Task Orders_with_no_email_do_not_starve_the_orders_behind_them_when_a_batch_is_small()
    {
        await ForgetPhonesAsync();
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        await ConfirmedAsync(staff, await CreateOrderAsync(staff, NewOrder(pickupAt: "2027-03-02T08:00", returnAt: "2027-03-02T09:00")));
        await ConfirmedAsync(staff, await CreateOrderAsync(staff, NewOrder(pickupAt: "2027-03-02T10:00", returnAt: "2027-03-02T11:00")));
        var account = await ReservedForAccountAsync(pickup: "2027-03-02T12:00", back: "2027-03-02T13:00");
        var job = new ReminderJob(Api.Services.GetRequiredService<IServiceScopeFactory>(), Api.Time, NullLogger<ReminderJob>.Instance) { BatchSize = 1 };

        Assert.Equal(new ReminderJobRun(1, 2), await job.RunAsync(Ct));

        Assert.Equal(account.Id, Assert.Single(await RemindersAsync()).OrderId);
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

    [Fact]
    public async Task The_email_gives_the_hours_that_day_and_no_link_for_an_order_placed_in_the_back_office()
    {
        await ReservedForAccountAsync();

        await Job.RunAsync(Ct);

        var email = Assert.Single(await ReminderEmailsAsync());
        Assert.Contains("Auckland is open that day from", email.TextBody, StringComparison.Ordinal);
        Assert.Contains("Call it on", email.TextBody, StringComparison.Ordinal);
        Assert.DoesNotContain("/account/orders/", email.TextBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_branch_with_reminders_off_sends_none_and_sends_them_again_once_they_are_on()
    {
        await ReservedForAccountAsync();
        using var admin = await SignedInClientAsync(TestData.AdminEmail);
        var branch = await GetAsync<RentalMimic.Api.Modules.Branches.BranchResponse>(admin, $"/api/branches/{World.Auckland.Id}");
        var off = await admin.SendJsonAsync(HttpMethod.Put, $"/api/branches/{World.Auckland.Id}/reminders", new { enabled = false }, $"\"{branch.Version}\"");
        var turnedOff = await off.ReadOkJsonAsync<RentalMimic.Api.Modules.Branches.BranchResponse>();

        Assert.False(turnedOff.RemindersEnabled);
        Assert.Equal(new ReminderJobRun(0, 0), await Job.RunAsync(Ct));

        var on = await admin.SendJsonAsync(HttpMethod.Put, $"/api/branches/{World.Auckland.Id}/reminders", new { enabled = true }, $"\"{turnedOff.Version}\"");
        Assert.True((await on.ReadOkJsonAsync<RentalMimic.Api.Modules.Branches.BranchResponse>()).RemindersEnabled);
        Assert.Equal(new ReminderJobRun(1, 0), await Job.RunAsync(Ct));
    }

    [Fact]
    public async Task Only_an_admin_may_turn_a_branchs_reminders_off_and_it_needs_the_current_version()
    {
        foreach (var email in new[] { TestData.NorthManagerEmail, TestData.AucklandStaffEmail })
        {
            using var other = await SignedInClientAsync(email);
            var response = await other.SendJsonAsync(HttpMethod.Put, $"/api/branches/{World.Auckland.Id}/reminders", new { enabled = false }, "\"AAAAAAAAB9E=\"");
            Assert.Equal(System.Net.HttpStatusCode.Forbidden, response.StatusCode);
        }

        using var admin = await SignedInClientAsync(TestData.AdminEmail);
        var stale = await admin.SendJsonAsync(HttpMethod.Put, $"/api/branches/{World.Auckland.Id}/reminders", new { enabled = false }, "\"AAAAAAAAB9E=\"");
        Assert.Equal(System.Net.HttpStatusCode.PreconditionFailed, stale.StatusCode);
        var missing = await admin.SendJsonAsync(HttpMethod.Put, $"/api/branches/{World.Auckland.Id}/reminders", new { enabled = false });
        Assert.Equal(System.Net.HttpStatusCode.PreconditionRequired, missing.StatusCode);
        Assert.Equal(new ReminderJobRun(0, 0), await Job.RunAsync(Ct));
    }

    [Fact]
    public async Task The_order_shows_what_was_sent_and_whether_a_customer_has_an_email()
    {
        var order = await ReservedForAccountAsync();
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var before = await GetAsync<OrderReminders>(staff, $"/api/orders/{order.Id}/reminders");
        Assert.Equal((true, true, 0), (before.BranchRemindersEnabled, before.CustomerHasEmail, before.Sent.Count));

        await Job.RunAsync(Ct);

        var after = await GetAsync<OrderReminders>(staff, $"/api/orders/{order.Id}/reminders");
        var sent = Assert.Single(after.Sent);
        Assert.Equal((ReminderKind.PickupTomorrow, Api.Time.GetUtcNow()), (sent.Kind, sent.SentAt));

        var walkIn = await CreateOrderAsync(staff, NewOrder());
        var noEmail = await GetAsync<OrderReminders>(staff, $"/api/orders/{walkIn.Id}/reminders");
        Assert.False(noEmail.CustomerHasEmail);
    }

    [Fact]
    public async Task Another_branchs_staff_do_not_see_the_orders_reminders()
    {
        var order = await ReservedForAccountAsync();

        using var anon = Api.CreateClient();
        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, (await anon.GetAsync(new Uri($"/api/orders/{order.Id}/reminders", UriKind.Relative), Ct)).StatusCode);
        using var australia = await SignedInClientAsync(TestData.AustraliaManagerEmail);
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await australia.GetAsync(new Uri($"/api/orders/{order.Id}/reminders", UriKind.Relative), Ct)).StatusCode);
        using var north = await SignedInClientAsync(TestData.NorthManagerEmail);
        Assert.Equal(System.Net.HttpStatusCode.OK, (await north.GetAsync(new Uri($"/api/orders/{order.Id}/reminders", UriKind.Relative), Ct)).StatusCode);
    }
}
