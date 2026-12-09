using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Idempotency;
using RentalMimic.Api.Modules.Billing;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Payments;
using RentalMimic.IntegrationTests.Infrastructure;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Billing;

/// <summary>Charges beyond the hire, and the settlement that shows them (M16-2).</summary>
public sealed class ChargeTests(ApiFactory api) : BillingTestBase(api)
{
    [Fact]
    public async Task A_returned_order_with_no_charges_owes_its_total()
    {
        var (staff, order) = await ReturnedAsync();
        using var guard = staff;

        var settlement = await SettlementOfAsync(staff, order.Id);

        Assert.Equal(Nzd(OrderTotal), settlement.OrderTotal);
        Assert.Empty(settlement.Charges);
        Assert.Equal(Nzd("0.00"), settlement.ChargesTotal);
        Assert.Null(settlement.Deposit);
        Assert.Equal(Nzd(OrderTotal), settlement.Balance);
        Assert.Equal(order.Number, settlement.OrderNumber);
    }

    [Fact]
    public async Task A_damage_charge_adds_the_tax_and_raises_the_balance_and_the_orders_version()
    {
        var (staff, order) = await ReturnedAsync();
        using var guard = staff;
        var unit = order.Lines.Single().Assets.Single(a => a.ReturnCondition == ReturnCondition.Damaged);

        var settlement = await OkAsync(await AddChargeAsync(staff, order, Charge("Damage", "Bent bucket teeth", 100m, unit.AssetId)));

        var charge = Assert.Single(settlement.Charges);
        Assert.Equal((ChargeType.Damage, "Bent bucket teeth", unit.AssetTag), (charge.Type, charge.Description, charge.AssetTag));
        Assert.Equal((Nzd("100.00"), Nzd("15.00"), Nzd("115.00")), (charge.Net, charge.Tax, charge.Total));
        Assert.Equal(Nzd("115.00"), settlement.ChargesTotal);
        Assert.Equal(Nzd("736.00"), settlement.Balance);
        Assert.NotEqual(order.Version, settlement.Version);
        Assert.Equal(settlement.Version, (await GetOrderAsync(staff, order.Id)).Version);
        var stored = Assert.Single(await ChargesAsync());
        Assert.Equal((0.15m, 115m), (stored.TaxRate, stored.Total));
        var added = (await EventsAsync(order.Id))[^1];
        Assert.Equal(OrderEventType.ChargeAdded, added.Type);
        Assert.Equal((OrderStatus.Returned, OrderStatus.Returned), (added.FromStatus, added.ToStatus));
        Assert.Equal("""{"amount":{"amount":"115.00","currency":"NZD"},"detail":"Bent bucket teeth"}""", added.Data);
    }

    [Fact]
    public async Task A_charge_has_its_tax_rounded_to_the_cent_and_the_description_trimmed()
    {
        var (staff, order) = await ReturnedAsync();
        using var guard = staff;

        var settlement = await OkAsync(await AddChargeAsync(staff, order, Charge(description: "  Cleaning  ", amount: 0.10m)));

        var charge = Assert.Single(settlement.Charges);
        Assert.Equal(("Cleaning", Nzd("0.10"), Nzd("0.02"), Nzd("0.12")), (charge.Description, charge.Net, charge.Tax, charge.Total));
    }

    [Fact]
    public async Task Charges_add_up_and_one_can_be_removed_again()
    {
        var (staff, order) = await ReturnedAsync();
        using var guard = staff;
        var first = await OkAsync(await AddChargeAsync(staff, order, Charge(amount: 40m)));
        var second = await OkAsync(await AddChargeAsync(staff, order, Charge("Other", "Missing hose", 60m), IfMatch(first)));

        Assert.Equal(Nzd("115.00"), second.ChargesTotal);
        var removed = await OkAsync(await SendAsync(
            staff, HttpMethod.Delete, $"/api/orders/{order.Id}/charges/{first.Charges[0].Id}", null, IfMatch(second)));

        var left = Assert.Single(removed.Charges);
        Assert.Equal("Missing hose", left.Description);
        Assert.Equal(Nzd("690.00"), removed.Balance);
        var events = await EventsAsync(order.Id);
        Assert.Equal(OrderEventType.ChargeRemoved, events[^1].Type);
        Assert.Equal("""{"amount":{"amount":"46.00","currency":"NZD"},"detail":"Mud on the tracks"}""", events[^1].Data);
        Assert.Single(await ChargesAsync());
    }

    [Fact]
    public async Task A_paid_deposit_is_taken_off_the_balance_and_an_unpaid_one_is_not()
    {
        var (staff, order) = await ReturnedAsync();
        using var guard = staff;
        await Api.QueryAsync(async db =>
        {
            db.Payments().Add(new Payment
            {
                OrderId = order.Id,
                Amount = 124.20m,
                Currency = order.Total.Currency,
                Status = PaymentStatus.Paid,
                Provider = PaymentProvider.Fake,
                PayBy = DateTimeOffset.UnixEpoch,
                PaidAt = DateTimeOffset.UnixEpoch,
            });
            return await db.SaveChangesAsync(Ct);
        });

        var paid = await SettlementOfAsync(staff, order.Id);
        await Api.QueryAsync(db => db.Payments().ExecuteUpdateAsync(s => s.SetProperty(p => p.Status, PaymentStatus.Pending), Ct));
        var pending = await SettlementOfAsync(staff, order.Id);

        Assert.Equal((Nzd("124.20"), PaymentStatus.Paid), (paid.Deposit!.Amount, paid.Deposit.Status));
        Assert.Equal(Nzd("496.80"), paid.Balance);
        Assert.Equal((PaymentStatus.Pending, Nzd("621.00")), (pending.Deposit!.Status, pending.Balance));
    }

    [Fact]
    public async Task A_charge_only_goes_on_a_returned_order()
    {
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var reserved = await ConfirmedAsync(staff, await CreateOrderAsync(staff, NewOrder()));

        await AssertProblem(await AddChargeAsync(staff, reserved, Charge()), HttpStatusCode.Conflict, "INVALID_TRANSITION");
        Assert.Empty(await ChargesAsync());
    }

    [Fact]
    public async Task A_closed_order_takes_no_charge_and_gives_none_back()
    {
        var (staff, order) = await ReturnedAsync();
        using var guard = staff;
        var withCharge = await OkAsync(await AddChargeAsync(staff, order, Charge()));
        var current = await GetOrderAsync(staff, order.Id);
        Assert.Equal(withCharge.Version, current.Version);
        await Api.QueryAsync(db => db.Set<Order>().ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, OrderStatus.Closed), Ct));
        current = await GetOrderAsync(staff, order.Id);

        await AssertProblem(await AddChargeAsync(staff, current, Charge()), HttpStatusCode.Conflict, "INVALID_TRANSITION");
        await AssertProblem(
            await SendAsync(staff, HttpMethod.Delete, $"/api/orders/{order.Id}/charges/{withCharge.Charges[0].Id}", null, IfMatch(current)),
            HttpStatusCode.Conflict,
            "INVALID_TRANSITION");
        Assert.Single(await ChargesAsync());
    }

    [Fact]
    public async Task A_damage_charge_may_name_only_a_unit_of_the_order_that_came_back_damaged()
    {
        var (staff, order) = await ReturnedAsync(quantity: 2);
        using var guard = staff;
        var assets = order.Lines.Single().Assets;
        var good = assets.Single(a => a.ReturnCondition == ReturnCondition.Good);

        await AssertFieldError(await AddChargeAsync(staff, order, Charge("Damage", assetId: good.AssetId)), "assetId");
        await AssertFieldError(await AddChargeAsync(staff, order, Charge("Damage", assetId: AucklandLoader.Id)), "assetId");
        await AssertFieldError(
            await AddChargeAsync(staff, order, Charge("Cleaning", assetId: assets.Single(a => a.ReturnCondition == ReturnCondition.Damaged).AssetId)),
            "assetId");
        Assert.Empty(await ChargesAsync());
    }

    [Theory]
    [InlineData(0, "amount")]
    [InlineData(-5, "amount")]
    [InlineData(100000.01, "amount")]
    [InlineData(10.005, "amount")]
    public async Task A_charge_has_a_positive_amount_of_at_most_100000_in_cents(double amount, string field)
    {
        var (staff, order) = await ReturnedAsync();
        using var guard = staff;

        await AssertFieldError(await AddChargeAsync(staff, order, Charge(amount: (decimal)amount)), field);
        Assert.Empty(await ChargesAsync());
    }

    [Fact]
    public async Task A_charge_says_what_it_is_for_in_up_to_200_characters_and_has_a_known_type()
    {
        var (staff, order) = await ReturnedAsync();
        using var guard = staff;

        await AssertFieldError(await AddChargeAsync(staff, order, Charge(description: "   ")), "description");
        await AssertFieldError(await AddChargeAsync(staff, order, Charge(description: new string('x', 201))), "description");
        await AssertProblem(await AddChargeAsync(staff, order, Charge("Fine")), HttpStatusCode.BadRequest, "BAD_REQUEST");
        var settlement = await OkAsync(await AddChargeAsync(staff, order, Charge(description: new string('x', 200), amount: 100000m)));
        Assert.Equal(Nzd("115000.00"), Assert.Single(settlement.Charges).Total);
    }

    [Fact]
    public async Task A_change_needs_the_orders_current_version()
    {
        var (staff, order) = await ReturnedAsync();
        using var guard = staff;
        _ = await OkAsync(await AddChargeAsync(staff, order, Charge()));

        await AssertProblem(await AddChargeAsync(staff, order, Charge()), HttpStatusCode.PreconditionFailed, "STALE_VERSION");
        using var noVersion = new HttpRequestMessage(HttpMethod.Post, new Uri($"/api/orders/{order.Id}/charges", UriKind.Relative))
        {
            Content = JsonContent.Create(Charge(), options: TestJson.Options),
        };
        await AssertProblem(await staff.SendAsync(noVersion, Ct), (HttpStatusCode)428, "VERSION_REQUIRED");
        Assert.Single(await ChargesAsync());
    }

    [Fact]
    public async Task A_charge_sent_twice_with_one_key_is_added_once()
    {
        var (staff, order) = await ReturnedAsync();
        using var guard = staff;

        var first = await AddChargeAsync(staff, order, Charge(), key: "charge-1");
        var second = await AddChargeAsync(staff, order, Charge(), key: "charge-1");

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.True(second.Headers.Contains(IdempotencyKeys.ReplayedHeaderName));
        Assert.Single(await ChargesAsync());
    }

    [Fact]
    public async Task Removing_a_charge_that_is_not_on_the_order_is_404()
    {
        var (staff, order) = await ReturnedAsync();
        using var guard = staff;

        await AssertProblem(
            await SendAsync(staff, HttpMethod.Delete, $"/api/orders/{order.Id}/charges/9999", null, IfMatch(order)),
            HttpStatusCode.NotFound,
            "NOT_FOUND");
    }

    [Fact]
    public async Task The_settlement_is_not_cached_and_carries_the_orders_version_as_its_etag()
    {
        var (staff, order) = await ReturnedAsync();
        using var guard = staff;

        using var response = await staff.GetAsync(new Uri($"/api/orders/{order.Id}/settlement", UriKind.Relative), Ct);

        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal(IfMatch(order), response.Headers.ETag?.Tag);
    }
}
