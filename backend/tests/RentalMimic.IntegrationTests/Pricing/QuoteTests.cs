using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Modules.Customers;
using RentalMimic.Api.Modules.Pricing;
using RentalMimic.IntegrationTests.Infrastructure;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Pricing;

public sealed class QuoteTests(ApiFactory api) : ApiTest(api)
{
    private static readonly DateOnly March = new(2027, 3, 1);

    private sealed record Stock(World World, Product Mini, Product Loader, Product Retired);

    private async Task<Stock> StockAsync()
    {
        var world = await Api.CreateWorldAsync();
        var earthmoving = await Api.CreateCategoryAsync("Earthmoving");
        var excavators = await Api.CreateCategoryAsync("Excavators", earthmoving);
        return new Stock(
            world,
            await Api.CreateProductAsync(excavators, "EXC-17", "Mini excavator"),
            await Api.CreateProductAsync(excavators, "LDR-10", "Skid steer loader"),
            await Api.CreateProductAsync(excavators, "LDR-01", "Old loader", isActive: false));
    }

    private static PriceRate MiniRates(Product mini, decimal day = 180) => new()
    {
        ProductId = mini.Id, DayRate = day, WeekRate = 720, MonthRate = 2160, MinimumCharge = 0,
    };

    private static PriceRate LoaderRates(Product loader) => new()
    {
        ProductId = loader.Id, HalfDayRate = 90, DayRate = 150, WeekRate = 600, MonthRate = 1800, MinimumCharge = 100,
    };

    private static object Quote(Branch branch, string pickupAt, string returnAt, int? customerId = null, params (Product Product, int Quantity)[] lines) => new
    {
        branchId = branch.Id,
        customerId,
        pickupAt,
        returnAt,
        lines = lines.Select(l => new { productId = l.Product.Id, quantity = l.Quantity }).ToArray(),
    };

    private async Task<HttpResponseMessage> PostAsync(object body, string email = TestData.AucklandStaffEmail)
    {
        using var client = await SignedInClientAsync(email);
        return await client.SendJsonAsync(HttpMethod.Post, "/api/pricing/quote", body);
    }

    private static Money Nzd(string amount) => new(amount, Currency.NZD);

    [Fact]
    public async Task A_quote_prices_each_line_from_the_regions_list_with_the_customers_discount_and_the_tax()
    {
        var s = await StockAsync();
        var list = await Api.CreatePriceListAsync("North 2027", s.World.North, March, rates: [MiniRates(s.Mini), LoaderRates(s.Loader)]);
        var customer = await Api.CreateAccountAsync("Harbour Builders", "accounts@harbour.example", 10);

        var quote = await (await PostAsync(Quote(s.World.Auckland, "2027-03-02T08:00", "2027-03-11T09:00", customer.Id, (s.Mini, 2), (s.Loader, 1))))
            .ReadOkJsonAsync<QuoteResponse>();

        Assert.Equal((s.World.Auckland.Id, "AKL01", "Auckland"), (quote.BranchId, quote.BranchCode, quote.BranchName));
        Assert.Equal(new DateTimeOffset(2027, 3, 2, 8, 0, 0, TimeSpan.FromHours(13)), quote.PickupAt);
        Assert.Equal(TimeSpan.FromHours(13), quote.ReturnAt.Offset);
        Assert.Equal((customer.Id, customer.Code, "Harbour Builders", 10m), (quote.CustomerId, quote.CustomerCode, quote.CustomerName, quote.DiscountPercent));
        Assert.Equal((Currency.NZD, 0.15m), (quote.Currency, quote.TaxRate));
        Assert.Equal(new QuotePriceList(list.Id, "North 2027", s.World.North.Id, March, null), quote.PriceList);

        var mini = quote.Lines[0];
        Assert.Equal((s.Mini.Id, "EXC-17", "Mini excavator", 2, false, 9), (mini.ProductId, mini.Sku, mini.ProductName, mini.Quantity, mini.IsHalfDay, mini.ChargeableDays));
        Assert.Equal(
            [new QuoteUnit(ChargeUnit.Week, 1, Nzd("720.00"), Nzd("720.00")), new QuoteUnit(ChargeUnit.Day, 2, Nzd("180.00"), Nzd("360.00"))],
            mini.Units);
        Assert.Equal((Nzd("1080.00"), Nzd("0.00"), false), (mini.RentalCharge, mini.MinimumCharge, mini.MinimumChargeApplied));
        Assert.Equal((Nzd("2160.00"), Nzd("216.00"), Nzd("1944.00")), (mini.Gross, mini.Discount, mini.Net));

        var loader = quote.Lines[1];
        Assert.Equal((Nzd("900.00"), Nzd("90.00"), Nzd("810.00")), (loader.Gross, loader.Discount, loader.Net));
        Assert.Equal((Nzd("3060.00"), Nzd("306.00"), Nzd("2754.00")), (quote.Gross, quote.Discount, quote.Subtotal));
        Assert.Equal((Nzd("413.10"), Nzd("3167.10")), (quote.Tax, quote.Total));
    }

    [Fact]
    public async Task A_weekend_hire_costs_the_weekend_rate_where_a_product_has_one_and_the_line_says_so()
    {
        var s = await StockAsync();
        var mini = MiniRates(s.Mini);
        mini.WeekendRate = 400;
        await Api.CreatePriceListAsync("North 2027", s.World.North, March, rates: [mini, LoaderRates(s.Loader)]);

        // Friday 5 March 12:00 to Monday 8 March 13:00: three chargeable days, inside the window.
        var quote = await (await PostAsync(Quote(s.World.Auckland, "2027-03-05T12:00", "2027-03-08T13:00", null, (s.Mini, 2), (s.Loader, 1))))
            .ReadOkJsonAsync<QuoteResponse>();

        Assert.Equal(
            (3, AppliedRate.Weekend, Nzd("400.00"), Nzd("800.00")),
            (quote.Lines[0].ChargeableDays, quote.Lines[0].Rate, quote.Lines[0].RentalCharge, quote.Lines[0].Gross));
        Assert.Equal([new QuoteUnit(ChargeUnit.Weekend, 1, Nzd("400.00"), Nzd("400.00"))], quote.Lines[0].Units);
        Assert.Equal((AppliedRate.Standard, Nzd("450.00")), (quote.Lines[1].Rate, quote.Lines[1].RentalCharge));
    }

    [Fact]
    public async Task A_long_hire_costs_the_long_term_rate_where_a_product_has_one_and_the_line_says_so()
    {
        var s = await StockAsync();
        var mini = MiniRates(s.Mini);
        mini.LongTermRate = 1800;
        await Api.CreatePriceListAsync("North 2027", s.World.North, March, rates: [mini, LoaderRates(s.Loader)]);

        // Tuesday 2 March 08:00 to Tuesday 1 June 09:00: 91 chargeable days.
        var quote = await (await PostAsync(Quote(s.World.Auckland, "2027-03-02T08:00", "2027-06-01T09:00", null, (s.Mini, 1), (s.Loader, 1))))
            .ReadOkJsonAsync<QuoteResponse>();

        var line = quote.Lines[0];
        Assert.Equal((91, AppliedRate.LongTerm, Nzd("6120.00")), (line.ChargeableDays, line.Rate, line.RentalCharge));
        Assert.Equal(
            [new QuoteUnit(ChargeUnit.LongTermMonth, 3, Nzd("1800.00"), Nzd("5400.00")), new QuoteUnit(ChargeUnit.Week, 1, Nzd("720.00"), Nzd("720.00"))],
            line.Units);
        Assert.Equal(AppliedRate.Standard, quote.Lines[1].Rate);
    }

    [Fact]
    public async Task Money_is_sent_as_an_amount_string_and_a_currency()
    {
        var s = await StockAsync();
        await Api.CreatePriceListAsync("North 2027", s.World.North, March, rates: [MiniRates(s.Mini)]);

        var response = await PostAsync(Quote(s.World.Auckland, "2027-03-02T08:00", "2027-03-03T08:00", null, (s.Mini, 1)));

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        var total = json.RootElement.GetProperty("total");
        Assert.Equal(JsonValueKind.String, total.GetProperty("amount").ValueKind);
        Assert.Equal(("207.00", "NZD"), (total.GetProperty("amount").GetString(), total.GetProperty("currency").GetString()));
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("customerId").ValueKind);
        Assert.Equal(0m, json.RootElement.GetProperty("discountPercent").GetDecimal());
    }

    [Fact]
    public async Task A_half_day_and_the_minimum_charge_show_in_the_breakdown()
    {
        var s = await StockAsync();
        await Api.CreatePriceListAsync("North 2027", s.World.North, March, rates: [MiniRates(s.Mini), LoaderRates(s.Loader)]);

        var quote = await (await PostAsync(Quote(s.World.Auckland, "2027-03-02T08:00", "2027-03-02T12:00", null, (s.Mini, 1), (s.Loader, 1))))
            .ReadOkJsonAsync<QuoteResponse>();

        Assert.Equal((false, 1, Nzd("180.00")), (quote.Lines[0].IsHalfDay, quote.Lines[0].ChargeableDays, quote.Lines[0].Gross));
        var loader = quote.Lines[1];
        Assert.Equal((true, 0), (loader.IsHalfDay, loader.ChargeableDays));
        Assert.Equal([new QuoteUnit(ChargeUnit.HalfDay, 1, Nzd("90.00"), Nzd("90.00"))], loader.Units);
        Assert.Equal((Nzd("90.00"), Nzd("100.00"), true, Nzd("100.00")), (loader.RentalCharge, loader.MinimumCharge, loader.MinimumChargeApplied, loader.Gross));
    }

    [Fact]
    public async Task The_list_is_chosen_by_the_pickup_date_at_the_branch_falling_back_to_the_default_list()
    {
        var s = await StockAsync();
        var defaults = await Api.CreatePriceListAsync("Default", null, new DateOnly(2027, 1, 1), rates: [MiniRates(s.Mini)]);
        var april = await Api.CreatePriceListAsync(
            "North April", s.World.North, new DateOnly(2027, 4, 1), rates: [MiniRates(s.Mini, 200)]);

        async Task<QuoteResponse> QuoteAsync(string pickupAt, string returnAt) =>
            await (await PostAsync(Quote(s.World.Auckland, pickupAt, returnAt, null, (s.Mini, 1)))).ReadOkJsonAsync<QuoteResponse>();

        var lastMinuteOfMarch = await QuoteAsync("2027-03-31T23:59", "2027-04-01T08:00");
        var firstMinuteOfApril = await QuoteAsync("2027-04-01T00:00", "2027-04-01T08:00");

        Assert.Equal((defaults.Id, Nzd("180.00")), (lastMinuteOfMarch.PriceList.Id, lastMinuteOfMarch.Gross));
        Assert.Equal((april.Id, Nzd("200.00")), (firstMinuteOfApril.PriceList.Id, firstMinuteOfApril.Gross));
    }

    [Fact]
    public async Task The_newest_version_that_has_started_applies()
    {
        var s = await StockAsync();
        await Api.CreatePriceListAsync("North 2026", s.World.North, new DateOnly(2026, 1, 1), rates: [MiniRates(s.Mini, 160)]);
        var current = await Api.CreatePriceListAsync("North 2027", s.World.North, March, rates: [MiniRates(s.Mini)]);
        await Api.CreatePriceListAsync("North 2028", s.World.North, new DateOnly(2028, 1, 1), rates: [MiniRates(s.Mini, 220)]);

        var quote = await (await PostAsync(Quote(s.World.Auckland, "2027-06-01T08:00", "2027-06-02T08:00", null, (s.Mini, 1))))
            .ReadOkJsonAsync<QuoteResponse>();

        Assert.Equal((current.Id, Nzd("180.00")), (quote.PriceList.Id, quote.Gross));
    }

    [Fact]
    public async Task A_region_in_another_currency_is_priced_in_its_own_with_its_own_tax()
    {
        var s = await StockAsync();
        await Api.CreatePriceListAsync("Default", null, March, Currency.AUD, MiniRates(s.Mini));

        var auckland = await PostAsync(Quote(s.World.Auckland, "2027-03-02T08:00", "2027-03-03T08:00", null, (s.Mini, 1)));
        var sydney = await (await PostAsync(Quote(s.World.Sydney, "2027-03-02T08:00", "2027-03-03T08:00", null, (s.Mini, 1))))
            .ReadOkJsonAsync<QuoteResponse>();

        await AssertProblem(auckland, HttpStatusCode.UnprocessableEntity, "NO_PRICE");
        Assert.Contains("is in AUD, not NZD", await auckland.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal((Currency.AUD, 0.10m, new Money("18.00", Currency.AUD), new Money("198.00", Currency.AUD)), (sydney.Currency, sydney.TaxRate, sydney.Tax, sydney.Total));
        Assert.Equal(TimeSpan.FromHours(11), sydney.PickupAt.Offset);
    }

    [Fact]
    public async Task Without_a_list_that_has_started_there_is_no_price()
    {
        var s = await StockAsync();
        await Api.CreatePriceListAsync("North April", s.World.North, new DateOnly(2027, 4, 1), rates: [MiniRates(s.Mini)]);

        var response = await PostAsync(Quote(s.World.Auckland, "2027-03-31T08:00", "2027-04-02T08:00", null, (s.Mini, 1)));

        await AssertProblem(response, HttpStatusCode.UnprocessableEntity, "NO_PRICE");
        Assert.Contains("No price list applies to North on 31 Mar 2027", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_regional_list_left_in_the_regions_old_currency_does_not_apply()
    {
        var s = await StockAsync();
        await Api.CreatePriceListAsync("North 2027", s.World.North, March, rates: [MiniRates(s.Mini)]);
        await Api.QueryAsync(db => db.Set<Region>().Where(r => r.Id == s.World.North.Id)
            .ExecuteUpdateAsync(r => r.SetProperty(x => x.Currency, Currency.AUD), Ct));

        var response = await PostAsync(Quote(s.World.Auckland, "2027-03-02T08:00", "2027-03-03T08:00", null, (s.Mini, 1)));

        await AssertProblem(response, HttpStatusCode.UnprocessableEntity, "NO_PRICE");
    }

    [Fact]
    public async Task A_product_without_a_rate_in_the_list_has_no_price_and_is_named()
    {
        var s = await StockAsync();
        await Api.CreatePriceListAsync("North 2027", s.World.North, March, rates: [MiniRates(s.Mini)]);

        var response = await PostAsync(Quote(s.World.Auckland, "2027-03-02T08:00", "2027-03-03T08:00", null, (s.Mini, 1), (s.Loader, 1)));

        await AssertProblem(response, HttpStatusCode.UnprocessableEntity, "NO_PRICE");
        Assert.Contains("North 2027 has no rates for LDR-10.", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Days_are_counted_on_the_branchs_clock_when_daylight_saving_ends()
    {
        // 08:00 Saturday to 09:00 Sunday, 4 April 2027: 26 real hours, 25 on the wall clock, so one day.
        var s = await StockAsync();
        await Api.CreatePriceListAsync("North 2027", s.World.North, March, rates: [MiniRates(s.Mini)]);

        var quote = await (await PostAsync(Quote(s.World.Auckland, "2027-04-03T08:00", "2027-04-04T09:00", null, (s.Mini, 1))))
            .ReadOkJsonAsync<QuoteResponse>();

        Assert.Equal(TimeSpan.FromHours(26), quote.ReturnAt - quote.PickupAt);
        Assert.Equal((TimeSpan.FromHours(13), TimeSpan.FromHours(12)), (quote.PickupAt.Offset, quote.ReturnAt.Offset));
        Assert.Equal((1, Nzd("180.00")), (quote.Lines[0].ChargeableDays, quote.Lines[0].Gross));
    }

    [Theory]
    [InlineData("2027-09-26T02:30", "2027-09-27T08:00", "pickupAt")]
    [InlineData("2027-09-25T08:00", "2027-09-26T02:00", "returnAt")]
    public async Task A_time_the_clocks_skip_is_a_field_error(string pickupAt, string returnAt, string field)
    {
        var s = await StockAsync();
        await Api.CreatePriceListAsync("North 2027", s.World.North, March, rates: [MiniRates(s.Mini)]);

        await AssertFieldError(await PostAsync(Quote(s.World.Auckland, pickupAt, returnAt, null, (s.Mini, 1))), field);
    }

    public static TheoryData<string, string> InvalidRequests() => new()
    {
        { "branchId", """{ "branchId": 0, "pickupAt": "2027-03-02T08:00", "returnAt": "2027-03-03T08:00", "lines": [{ "productId": 1, "quantity": 1 }] }""" },
        { "customerId", """{ "branchId": 1, "customerId": 0, "pickupAt": "2027-03-02T08:00", "returnAt": "2027-03-03T08:00", "lines": [{ "productId": 1, "quantity": 1 }] }""" },
        { "pickupAt", """{ "branchId": 1, "pickupAt": "2027-03-02T08:00:30", "returnAt": "2027-03-03T08:00", "lines": [{ "productId": 1, "quantity": 1 }] }""" },
        { "pickupAt", """{ "branchId": 1, "pickupAt": "2027-03-02T08:00Z", "returnAt": "2027-03-03T08:00", "lines": [{ "productId": 1, "quantity": 1 }] }""" },
        { "returnAt", """{ "branchId": 1, "pickupAt": "2027-03-02T08:00", "returnAt": "2027-03-02T08:00", "lines": [{ "productId": 1, "quantity": 1 }] }""" },
        { "returnAt", """{ "branchId": 1, "pickupAt": "2027-03-02T08:00", "returnAt": "2028-03-02T08:01", "lines": [{ "productId": 1, "quantity": 1 }] }""" },
        { "lines", """{ "branchId": 1, "pickupAt": "2027-03-02T08:00", "returnAt": "2027-03-03T08:00", "lines": [] }""" },
        { "lines[0].productId", """{ "branchId": 1, "pickupAt": "2027-03-02T08:00", "returnAt": "2027-03-03T08:00", "lines": [{ "productId": 0, "quantity": 1 }] }""" },
        { "lines[0].quantity", """{ "branchId": 1, "pickupAt": "2027-03-02T08:00", "returnAt": "2027-03-03T08:00", "lines": [{ "productId": 1, "quantity": 0 }] }""" },
        { "lines[0].quantity", """{ "branchId": 1, "pickupAt": "2027-03-02T08:00", "returnAt": "2027-03-03T08:00", "lines": [{ "productId": 1, "quantity": 21 }] }""" },
        { "lines[1].productId", """{ "branchId": 1, "pickupAt": "2027-03-02T08:00", "returnAt": "2027-03-03T08:00", "lines": [{ "productId": 1, "quantity": 1 }, { "productId": 1, "quantity": 2 }] }""" },
    };

    [Theory]
    [MemberData(nameof(InvalidRequests))]
    public async Task Each_request_rule_is_a_field_error(string field, string body)
    {
        await StockAsync();
        using var client = await SignedInClientAsync(TestData.AucklandStaffEmail);
        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");

        await AssertFieldError(await client.PostAsync("/api/pricing/quote", content, Ct), field);
    }

    [Fact]
    public async Task More_than_50_lines_is_a_field_error()
    {
        var s = await StockAsync();
        var lines = Enumerable.Range(1, 51).Select(i => new { productId = i, quantity = 1 }).ToArray();

        await AssertFieldError(
            await PostAsync(new { branchId = s.World.Auckland.Id, pickupAt = "2027-03-02T08:00", returnAt = "2027-03-03T08:00", lines }),
            "lines");
    }

    [Fact]
    public async Task The_branch_customer_and_products_must_exist_and_be_active()
    {
        var s = await StockAsync();
        await Api.CreatePriceListAsync("North 2027", s.World.North, March, rates: [MiniRates(s.Mini)]);
        var closed = await Api.CreateBranchAsync(s.World.North, "WLG01", "Wellington", isActive: false);
        var inactive = await Api.CreateWalkInAsync("Ana Lee", isActive: false);

        await AssertFieldError(await PostAsync(Quote(closed, "2027-03-02T08:00", "2027-03-03T08:00", null, (s.Mini, 1))), "branchId");
        await AssertFieldError(
            await PostAsync(Quote(s.World.Auckland, "2027-03-02T08:00", "2027-03-03T08:00", inactive.Id + 1, (s.Mini, 1))), "customerId");
        await AssertFieldError(
            await PostAsync(Quote(s.World.Auckland, "2027-03-02T08:00", "2027-03-03T08:00", inactive.Id, (s.Mini, 1))), "customerId");
        await AssertFieldError(
            await PostAsync(Quote(s.World.Auckland, "2027-03-02T08:00", "2027-03-03T08:00", null, (s.Mini, 1), (s.Retired, 1))), "lines[1].productId");
        var unknownBranch = await PostAsync(new
        {
            branchId = closed.Id + 100, pickupAt = "2027-03-02T08:00", returnAt = "2027-03-03T08:00",
            lines = new[] { new { productId = s.Retired.Id + 100, quantity = 1 } },
        });
        await AssertFieldError(unknownBranch, "branchId");
        await AssertFieldError(unknownBranch, "lines[0].productId");
    }

    [Fact]
    public async Task Adjusting_rates_returns_them_scaled_in_the_order_sent()
    {
        var s = await StockAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var adjusted = await (await client.SendJsonAsync(HttpMethod.Post, "/api/pricing/adjust-rates", new
            {
                percent = 2.5m,
                rates = new object[]
                {
                    new { productId = s.Loader.Id, dayRate = "99.99", weekRate = "600", monthRate = "1800", minimumCharge = "0", halfDayRate = "50" },
                    new { productId = s.Mini.Id, dayRate = "180.00", weekRate = "720.00", monthRate = "2160.00", minimumCharge = "90.00", weekendRate = "359.99", longTermRate = "1800" },
                },
            }))
            .ReadOkJsonAsync<AdjustRatesResponse>();

        Assert.Equal(
            [
                new PriceRateInput(s.Loader.Id, "102.49", "615.00", "1845.00", "0.00", "51.25"),
                new PriceRateInput(s.Mini.Id, "184.50", "738.00", "2214.00", "92.25", null, "368.99", "1845.00"),
            ],
            adjusted.Rates);
        Assert.Equal(0, await Api.QueryAsync(db => db.Set<PriceRate>().CountAsync(Ct)));
    }

    [Theory]
    [InlineData("percent", "100.01", "180")]
    [InlineData("percent", "-50.5", "180")]
    [InlineData("percent", "1.001", "180")]
    [InlineData("rates[0].dayRate", "10", "abc")]
    [InlineData("rates[0].dayRate", "10", "0")]
    public async Task Each_adjustment_rule_is_a_field_error(string field, string percent, string dayRate)
    {
        var s = await StockAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var response = await client.SendJsonAsync(HttpMethod.Post, "/api/pricing/adjust-rates", new
        {
            percent = decimal.Parse(percent, System.Globalization.CultureInfo.InvariantCulture),
            rates = new[] { new { productId = s.Mini.Id, dayRate, weekRate = "720", monthRate = "2160", minimumCharge = "0" } },
        });

        await AssertFieldError(response, field);
    }

    [Fact]
    public async Task Adjusting_needs_at_least_one_rate()
    {
        await StockAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        await AssertFieldError(
            await client.SendJsonAsync(HttpMethod.Post, "/api/pricing/adjust-rates", new { percent = 5, rates = Array.Empty<object>() }), "rates");
    }
}
