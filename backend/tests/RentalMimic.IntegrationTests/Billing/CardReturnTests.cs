using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RentalMimic.Api.Modules.Billing;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Payments;
using RentalMimic.IntegrationTests.Infrastructure;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Billing;

/// <summary>Giving money owed back to the card the online deposit was paid with (M22-3).</summary>
public sealed class CardReturnTests(ApiFactory api) : BillingTestBase(api)
{
    private FakeGateway Fake => Api.Services.GetRequiredService<FakeGateway>();

    /// <summary>A closed order with a 200.00 online deposit, and a credit note that leaves the branch owing <paramref name="owed"/>.</summary>
    private async Task<(HttpClient Manager, SettlementResponse Settlement, int OrderId)> OwingAsync(decimal credit = 100m)
    {
        var (staff, order) = await ReturnedAsync(damaged: false);
        using var guard = staff;
        await Api.QueryAsync(async db =>
        {
            db.Payments().Add(new Payment
            {
                OrderId = order.Id,
                Amount = 200m,
                Currency = Currency.NZD,
                Status = PaymentStatus.Paid,
                Provider = PaymentProvider.Fake,
                PaymentIntentId = $"{FakeGateway.FakePaymentPrefix}test",
                PayBy = Api.Time.GetUtcNow(),
                PaidAt = Api.Time.GetUtcNow(),
            });
            return await db.SaveChangesAsync(Ct);
        });
        var version = (await SettlementOfAsync(staff, order.Id)).Version;
        var paid = await OkAsync(await PayAsync(staff, order.Id, version, Money(421m)));
        var manager = await SignedInClientAsync(TestData.NorthManagerEmail);
        var closed = await (await CloseAsync(manager, order.Id, paid.Version)).ReadOkJsonAsync<OrderResponse>();
        var credited = await OkAsync(await SendAsync(
            manager, HttpMethod.Post, $"/api/orders/{order.Id}/credit-notes",
            new { reason = "A day too long", lines = new[] { new { kind = "Hire", index = 0, amount = credit } } }, IfMatch(closed)));
        return (manager, credited, order.Id);
    }

    private static Task<HttpResponseMessage> ReturnAsync(HttpClient client, int orderId, string version, decimal amount) =>
        SendAsync(client, HttpMethod.Post, $"/api/orders/{orderId}/card-returns", new { amount }, $"\"{version}\"");

    private Task<Payment> DepositAsync() => Api.QueryAsync(db => db.Payments().AsNoTracking().SingleAsync(Ct));

    [Fact]
    public async Task A_manager_returns_what_is_owed_in_parts_and_no_more()
    {
        var (manager, owing, id) = await OwingAsync();
        using var guard = manager;

        var tooMuch = await ReturnAsync(manager, id, owing.Version, 115.01m);
        var part = await OkAsync(await ReturnAsync(manager, id, owing.Version, 15m));
        var rest = await OkAsync(await ReturnAsync(manager, id, part.Version, 100m));
        var again = await ReturnAsync(manager, id, rest.Version, 1m);

        Assert.Equal((Nzd("-115.00"), Nzd("115.00")), (owing.Balance, owing.Deposit!.Returnable));
        await AssertFieldError(tooMuch, "amount");
        Assert.Equal((Nzd("-100.00"), Nzd("15.00")), (part.Balance, part.Deposit!.ReturnedToCard));
        Assert.Equal((Nzd("0.00"), Nzd("115.00"), Nzd("0.00")), (rest.Balance, rest.GivenBack, rest.Deposit!.Returnable));
        Assert.All(rest.Payments.Where(p => p.Kind == PaymentKind.Refund), p => Assert.Equal(PaymentMethod.Online, p.Method));
        await AssertProblem(again, HttpStatusCode.Conflict, "INVALID_TRANSITION");
        Assert.Equal((PaymentStatus.Paid, 115m), ((await DepositAsync()).Status, (await DepositAsync()).ReturnedToCard));
    }

    [Fact]
    public async Task No_more_than_the_deposit_goes_back_to_the_card()
    {
        var (manager, owing, id) = await OwingAsync(credit: 300m);
        using var guard = manager;

        var tooMuch = await ReturnAsync(manager, id, owing.Version, 200.01m);
        var all = await OkAsync(await ReturnAsync(manager, id, owing.Version, 200m));
        var more = await ReturnAsync(manager, id, all.Version, 1m);

        await AssertFieldError(tooMuch, "amount");
        Assert.Equal(Nzd("-145.00"), all.Balance);
        await AssertProblem(more, HttpStatusCode.Conflict, "INVALID_TRANSITION");
    }

    [Fact]
    public async Task A_refund_the_provider_refuses_records_nothing()
    {
        var (manager, owing, id) = await OwingAsync();
        using var guard = manager;
        Fake.FailToRefund = true;

        var refused = await ReturnAsync(manager, id, owing.Version, 115m);
        Fake.FailToRefund = false;

        await AssertProblem(refused, HttpStatusCode.Conflict, "CONFLICT");
        Assert.Equal(0m, (await DepositAsync()).ReturnedToCard);
        Assert.Equal(Nzd("-115.00"), (await SettlementOfAsync(manager, id)).Balance);
        _ = await OkAsync(await ReturnAsync(manager, id, owing.Version, 115m));
    }

    [Theory]
    [InlineData(Actor.Admin, 200)]
    [InlineData(Actor.Staff, 403)]
    [InlineData(Actor.OtherManager, 404)]
    [InlineData(Actor.Anonymous, 401)]
    public async Task Only_those_who_manage_the_branch_return_money_to_a_card(Actor actor, int expected)
    {
        var (manager, owing, id) = await OwingAsync();
        using var guard = manager;
        using var client = await ClientForAsync(actor);

        await MatrixAssert.StatusAsync(await ReturnAsync(client, id, owing.Version, 1m), expected);
    }

    [Fact]
    public async Task A_payment_at_the_branch_cannot_say_it_went_to_the_card()
    {
        var (manager, owing, id) = await OwingAsync();
        using var guard = manager;

        var response = await PayAsync(manager, id, owing.Version, new { kind = "Refund", method = "Online", amount = 1m });

        await AssertFieldError(response, "method");
    }
}
