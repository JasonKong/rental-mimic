using System.Net;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;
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

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.PreconditionFailed);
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
}
