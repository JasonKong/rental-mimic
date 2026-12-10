using System.Net;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;
using Microsoft.EntityFrameworkCore;
using RentalMimic.IntegrationTests.Infrastructure;

namespace RentalMimic.IntegrationTests.Billing;

/// <summary>
/// The design's M16 concurrency: payments racing for the last of a balance never overpay an
/// order. CI's concurrency job runs this class, many times in a row.
/// </summary>
public sealed class BillingConcurrencyTests(ApiFactory api) : BillingTestBase(api)
{
    [Fact]
    public async Task Of_two_payments_racing_for_the_last_of_a_balance_exactly_one_is_taken()
    {
        var (staff, order) = await ReturnedAsync();
        using var guard = staff;

        var responses = await Task.WhenAll(
            PayAsync(staff, order.Id, order.Version, Money(621m, reference: "A")),
            PayAsync(staff, order.Id, order.Version, Money(621m, reference: "B")));

        // The loser is refused either for its stale version (412) or, when the winner had already
        // committed by the time it read the balance, for asking for more than is owed (400).
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Single(responses, r => r.StatusCode is HttpStatusCode.PreconditionFailed or HttpStatusCode.BadRequest);
        Assert.Equal(621m, Assert.Single(await BranchPaymentsAsync()).Amount);
    }

    [Fact]
    public async Task Of_two_payments_each_sent_with_the_version_it_just_read_the_second_finds_nothing_owed()
    {
        var (staff, order) = await ReturnedAsync();
        using var guard = staff;
        var first = await OkAsync(await PayAsync(staff, order.Id, order.Version, Money(621m)));

        var second = await PayAsync(staff, order.Id, first.Version, Money(621m));

        await AssertFieldError(second, "amount");
        Assert.Single(await BranchPaymentsAsync());
    }

    [Fact]
    public async Task Eight_orders_of_one_region_closed_at_once_get_invoice_numbers_one_to_eight_with_no_gap()
    {
        var (staff, orders) = await ReturnedManyAsync(8);
        using var guard = staff;
        var paid = new List<(int Id, string Version)>();
        foreach (var order in orders)
        {
            var settlement = await OkAsync(await PayAsync(staff, order.Id, order.Version, Money(621m)));
            paid.Add((order.Id, settlement.Version));
        }

        var responses = await Task.WhenAll(paid.Select(o => CloseAsync(staff, o.Id, o.Version)));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        var numbers = (await InvoicesAsync()).Select(i => i.Number).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(Enumerable.Range(1, 8).Select(n => $"NTH-INV-{n:D6}"), numbers);
        Assert.Equal(8, await Api.QueryAsync(db => db.Set<RentalMimic.Api.Modules.Billing.InvoiceCounter>().Select(c => c.Last).SingleAsync(Ct)));
    }

    [Fact]
    public async Task Closes_that_fail_take_no_number_so_the_next_invoice_follows_the_last()
    {
        var (staff, orders) = await ReturnedManyAsync(3);
        using var guard = staff;
        var paid = await OkAsync(await PayAsync(staff, orders[0].Id, orders[0].Version, Money(621m)));
        _ = await CloseAsync(staff, orders[0].Id, paid.Version);

        var unsettled = await CloseAsync(staff, orders[1].Id, orders[1].Version);
        var stale = await CloseAsync(staff, orders[1].Id, orders[0].Version);
        var paidAgain = await OkAsync(await PayAsync(staff, orders[2].Id, orders[2].Version, Money(621m)));
        var next = await CloseAsync(staff, orders[2].Id, paidAgain.Version);

        Assert.Equal(HttpStatusCode.Conflict, unsettled.StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        Assert.Equal(HttpStatusCode.OK, next.StatusCode);
        Assert.Equal(["NTH-INV-000001", "NTH-INV-000002"], (await InvoicesAsync()).Select(i => i.Number));
    }
}
