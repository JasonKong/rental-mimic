using System.Net;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Modules.Pricing;
using RentalMimic.IntegrationTests.Infrastructure;
using static RentalMimic.IntegrationTests.Infrastructure.PricingTestData;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Pricing;

public sealed class PriceListTests(ApiFactory api) : ApiTest(api)
{
    private static readonly DateOnly March = new(2027, 3, 1);

    private sealed record Stock(World World, Product Mini, Product Midi, Product Loader, Product Retired);

    private async Task<Stock> StockAsync()
    {
        var world = await Api.CreateWorldAsync();
        var earthmoving = await Api.CreateCategoryAsync("Earthmoving");
        var excavators = await Api.CreateCategoryAsync("Excavators", earthmoving);
        var loaders = await Api.CreateCategoryAsync("Loaders", earthmoving);
        return new Stock(
            world,
            await Api.CreateProductAsync(excavators, "EXC-17", "Mini excavator"),
            await Api.CreateProductAsync(excavators, "EXC-55", "Midi excavator"),
            await Api.CreateProductAsync(loaders, "LDR-10", "Skid steer loader"),
            await Api.CreateProductAsync(loaders, "LDR-01", "Old loader", isActive: false));
    }

    private static object NewList(int? regionId, string currency = "NZD", string validFrom = "2027-03-01", string name = "North 2027") =>
        new { name, regionId, currency, validFrom };

    private static object RateInput(
        Product product,
        string day = "180.00",
        string week = "720.00",
        string month = "2160.00",
        string minimum = "90.00",
        string? halfDay = null,
        string? weekend = null,
        string? longTerm = null) =>
        new
        {
            productId = product.Id,
            dayRate = day,
            weekRate = week,
            monthRate = month,
            minimumCharge = minimum,
            halfDayRate = halfDay,
            weekendRate = weekend,
            longTermRate = longTerm,
        };

    [Fact]
    public async Task An_admin_creates_an_empty_regional_list_that_shows_every_active_product()
    {
        var s = await StockAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var response = await client.SendJsonAsync(HttpMethod.Post, "/api/price-lists", NewList(s.World.North.Id, name: "  North 2027 "));

        var list = await response.ReadOkJsonAsync<PriceListResponse>(HttpStatusCode.Created);
        Assert.Equal(("North 2027", s.World.North.Id, "North", Currency.NZD, March), (list.Name, list.RegionId, list.RegionName, list.Currency, list.ValidFrom));
        Assert.Equal(["EXC-17", "EXC-55", "LDR-10"], list.Rows.Select(r => r.Sku));
        Assert.All(list.Rows, r => Assert.Null(r.Rates));
        Assert.Equal(("Excavators", "Mini excavator", true), (list.Rows[0].CategoryName, list.Rows[0].ProductName, list.Rows[0].ProductIsActive));
        Assert.Equal($"/api/price-lists/{list.Id}", response.Headers.Location?.ToString());
        Assert.Equal($"\"{list.Version}\"", response.Headers.ETag?.ToString());
        var stored = await Api.QueryAsync(db => db.Set<PriceList>().SingleAsync(l => l.Id == list.Id, Ct));
        Assert.Equal((ApiFactory.StartTime, s.World.Admin.Id), (stored.CreatedAt, stored.CreatedBy));
    }

    [Fact]
    public async Task A_default_list_has_no_region_and_may_be_in_either_currency()
    {
        await StockAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var nzd = await (await client.SendJsonAsync(HttpMethod.Post, "/api/price-lists", NewList(null, "NZD", name: "Default")))
            .ReadOkJsonAsync<PriceListResponse>(HttpStatusCode.Created);
        var aud = await (await client.SendJsonAsync(HttpMethod.Post, "/api/price-lists", NewList(null, "AUD", "2027-04-01", "Default AUD")))
            .ReadOkJsonAsync<PriceListResponse>(HttpStatusCode.Created);

        Assert.Equal(((int?)null, (string?)null, Currency.NZD), (nzd.RegionId, nzd.RegionName, nzd.Currency));
        Assert.Equal(Currency.AUD, aud.Currency);
    }

    [Fact]
    public async Task A_regional_list_is_in_its_regions_currency_and_the_region_must_exist()
    {
        var s = await StockAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var wrongCurrency = await client.SendJsonAsync(HttpMethod.Post, "/api/price-lists", NewList(s.World.Australia.Id, "NZD"));
        var noRegion = await client.SendJsonAsync(HttpMethod.Post, "/api/price-lists", NewList(s.World.Australia.Id + 100));
        var australia = await client.SendJsonAsync(HttpMethod.Post, "/api/price-lists", NewList(s.World.Australia.Id, "AUD"));

        await AssertFieldError(wrongCurrency, "currency");
        await AssertFieldError(noRegion, "regionId");
        Assert.Equal(HttpStatusCode.Created, australia.StatusCode);
    }

    [Fact]
    public async Task Each_region_and_the_default_prices_have_one_list_per_start_date()
    {
        var s = await StockAsync();
        await Api.CreatePriceListAsync("North", s.World.North, March);
        await Api.CreatePriceListAsync("Default", null, March);
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var regional = await client.SendJsonAsync(HttpMethod.Post, "/api/price-lists", NewList(s.World.North.Id));
        var defaultList = await client.SendJsonAsync(HttpMethod.Post, "/api/price-lists", NewList(null, "AUD"));
        var otherRegion = await client.SendJsonAsync(HttpMethod.Post, "/api/price-lists", NewList(s.World.Australia.Id, "AUD"));
        var nextDay = await client.SendJsonAsync(HttpMethod.Post, "/api/price-lists", NewList(s.World.North.Id, validFrom: "2027-03-02"));

        await AssertFieldError(regional, "validFrom");
        await AssertFieldError(defaultList, "validFrom");
        Assert.Equal((HttpStatusCode.Created, HttpStatusCode.Created), (otherRegion.StatusCode, nextDay.StatusCode));
    }

    [Fact]
    public async Task Of_10_parallel_creates_for_one_region_and_date_exactly_one_succeeds()
    {
        var s = await StockAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var responses = await Task.WhenAll(Enumerable.Range(0, 10)
            .Select(_ => client.SendJsonAsync(HttpMethod.Post, "/api/price-lists", NewList(null))));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        foreach (var response in responses.Where(r => r.StatusCode != HttpStatusCode.Created))
        {
            await AssertFieldError(response, "validFrom");
        }

        Assert.Equal(1, await Api.QueryAsync(db => db.Set<PriceList>().CountAsync(Ct)));
    }

    public static TheoryData<string, object> InvalidLists() => new()
    {
        { "name", new { name = " ", currency = "NZD", validFrom = "2027-03-01" } },
        { "name", new { name = new string('a', 101), currency = "NZD", validFrom = "2027-03-01" } },
        { "validFrom", new { name = "Default", currency = "NZD", validFrom = "1999-12-31" } },
        { "validFrom", new { name = "Default", currency = "NZD", validFrom = "2100-01-01" } },
        { "regionId", new { name = "Default", currency = "NZD", validFrom = "2027-03-01", regionId = 0 } },
    };

    [Theory]
    [MemberData(nameof(InvalidLists))]
    public async Task Each_list_rule_is_a_field_error(string field, object body)
    {
        await StockAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        await AssertFieldError(await client.SendJsonAsync(HttpMethod.Post, "/api/price-lists", body), field);
    }

    [Fact]
    public async Task Lists_come_default_first_then_by_region_newest_first_with_their_rate_counts()
    {
        var s = await StockAsync();
        var north = await Api.CreatePriceListAsync("North 2027", s.World.North, March, rates: [Rate(s.Mini, 180), Rate(s.Loader, 150)]);
        var northLater = await Api.CreatePriceListAsync("North 2027 B", s.World.North, March.AddMonths(6));
        var australia = await Api.CreatePriceListAsync("Australia 2027", s.World.Australia, March);
        var defaults = await Api.CreatePriceListAsync("Default", null, March, rates: [Rate(s.Mini, 200)]);
        using var client = await SignedInClientAsync(TestData.AucklandStaffEmail);

        var lists = await (await client.SendJsonAsync(HttpMethod.Get, "/api/price-lists")).ReadOkJsonAsync<List<PriceListSummary>>();

        Assert.Equal([defaults.Id, australia.Id, northLater.Id, north.Id], lists.Select(l => l.Id));
        Assert.Equal(
            new PriceListSummary(north.Id, "North 2027", s.World.North.Id, "North", null, null, Currency.NZD, March, 2),
            lists[3]);
        Assert.Equal(((string?)null, Currency.NZD, 1), (lists[0].RegionName, lists[0].Currency, lists[0].RateCount));
        Assert.Equal(Currency.AUD, lists[1].Currency);
    }

    [Fact]
    public async Task A_list_shows_its_rates_as_amounts_and_inactive_products_only_when_priced()
    {
        var s = await StockAsync();
        var list = await Api.CreatePriceListAsync(
            "North 2027", s.World.North, March, rates: [Rate(s.Mini, 180.5m, halfDay: 110, minimum: 95.25m, weekend: 361, longTerm: 1800), Rate(s.Retired, 50)]);
        using var client = await SignedInClientAsync(TestData.AucklandStaffEmail);

        var response = await client.SendJsonAsync(HttpMethod.Get, $"/api/price-lists/{list.Id}");
        var missing = await client.SendJsonAsync(HttpMethod.Get, $"/api/price-lists/{list.Id + 1}");

        var read = await response.ReadOkJsonAsync<PriceListResponse>();
        Assert.Equal(["EXC-17", "EXC-55", "LDR-01", "LDR-10"], read.Rows.Select(r => r.Sku));
        Assert.Equal(new ProductRates("110.00", "180.50", "722.00", "2166.00", "95.25", "361.00", "1800.00"), read.Rows[0].Rates);
        Assert.Null(read.Rows[1].Rates);
        Assert.Equal((false, "50.00", (string?)null, (string?)null), (read.Rows[2].ProductIsActive, read.Rows[2].Rates?.DayRate, read.Rows[2].Rates?.HalfDayRate, read.Rows[2].Rates?.WeekendRate));
        Assert.Equal(HttpTestExtensions.ETagOf(list.RowVersion), response.Headers.ETag?.ToString());
        await AssertProblem(missing, HttpStatusCode.NotFound, "NOT_FOUND");
    }

    [Fact]
    public async Task Saving_the_rates_adds_changes_and_removes_them_and_gives_the_list_a_new_version()
    {
        var s = await StockAsync();
        var list = await Api.CreatePriceListAsync("North 2027", s.World.North, March, rates: [Rate(s.Mini, 180), Rate(s.Midi, 300)]);
        using var client = await SignedInClientAsync(TestData.AdminEmail);
        Api.Time.Advance(TimeSpan.FromHours(1));

        var response = await client.SendJsonAsync(
            HttpMethod.Put,
            $"/api/price-lists/{list.Id}/rates",
            new { rates = new[] { RateInput(s.Loader, " 150 ", "600", "1800.5", "0", "95", " 300 ", "1500"), RateInput(s.Mini, day: "185.00") } },
            HttpTestExtensions.ETagOf(list.RowVersion));

        var saved = await response.ReadOkJsonAsync<PriceListResponse>();
        Assert.Equal(new ProductRates(null, "185.00", "720.00", "2160.00", "90.00", null, null), saved.Rows.Single(r => r.Sku == "EXC-17").Rates);
        Assert.Null(saved.Rows.Single(r => r.Sku == "EXC-55").Rates);
        Assert.Equal(new ProductRates("95.00", "150.00", "600.00", "1800.50", "0.00", "300.00", "1500.00"), saved.Rows.Single(r => r.Sku == "LDR-10").Rates);
        Assert.NotEqual(Convert.ToBase64String(list.RowVersion), saved.Version);
        Assert.Equal($"\"{saved.Version}\"", response.Headers.ETag?.ToString());
        var stored = await Api.QueryAsync(db => db.Set<PriceList>().Include(l => l.Rates).SingleAsync(l => l.Id == list.Id, Ct));
        Assert.Equal((ApiFactory.StartTime.AddHours(1), s.World.Admin.Id), (stored.UpdatedAt, stored.UpdatedBy));
        Assert.Equal([s.Mini.Id, s.Loader.Id], stored.Rates.Select(r => r.ProductId).Order());
    }

    [Fact]
    public async Task Saving_no_rates_empties_the_list()
    {
        var s = await StockAsync();
        var list = await Api.CreatePriceListAsync("North 2027", s.World.North, March, rates: [Rate(s.Mini, 180)]);
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var saved = await (await client.SendJsonAsync(
                HttpMethod.Put, $"/api/price-lists/{list.Id}/rates", new { rates = Array.Empty<object>() }, HttpTestExtensions.ETagOf(list.RowVersion)))
            .ReadOkJsonAsync<PriceListResponse>();

        Assert.All(saved.Rows, r => Assert.Null(r.Rates));
        Assert.Equal(0, await Api.QueryAsync(db => db.Set<PriceRate>().CountAsync(Ct)));
    }

    public static TheoryData<string, string, string, string, string, string?> InvalidRates() => new()
    {
        // field,             day,       week,     month,     minimum, half day
        { "dayRate",          "",        "720",    "2160",    "90",    null },
        { "dayRate",          "abc",     "720",    "2160",    "90",    null },
        { "dayRate",          "180.005", "720",    "2160",    "90",    null },
        { "dayRate",          "0",       "720",    "2160",    "90",    null },
        { "dayRate",          "-1",      "720",    "2160",    "90",    null },
        { "dayRate",          "1e3",     "720",    "2160",    "90",    null },
        { "dayRate",          "10000000", "720",   "2160",    "90",    null },
        { "weekRate",         "180",     "0.00",   "2160",    "90",    null },
        { "monthRate",        "180",     "720",    "",        "90",    null },
        { "minimumCharge",    "180",     "720",    "2160",    "-5",    null },
        { "minimumCharge",    "180",     "720",    "2160",    " ",     null },
        { "halfDayRate",      "180",     "720",    "2160",    "90",    "0" },
        { "halfDayRate",      "180",     "720",    "2160",    "90",    "180.01" },
        { "halfDayRate",      "180",     "720",    "2160",    "90",    "1,000" },
    };

    [Theory]
    [MemberData(nameof(InvalidRates))]
    public async Task Each_rate_rule_is_a_field_error_on_its_cell(string field, string day, string week, string month, string minimum, string? halfDay)
    {
        var s = await StockAsync();
        var list = await Api.CreatePriceListAsync("North 2027", s.World.North, March);
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var response = await client.SendJsonAsync(
            HttpMethod.Put,
            $"/api/price-lists/{list.Id}/rates",
            new { rates = new[] { RateInput(s.Mini), RateInput(s.Midi, day, week, month, minimum, halfDay) } },
            HttpTestExtensions.ETagOf(list.RowVersion));

        await AssertFieldError(response, $"rates[1].{field}");
    }

    [Theory]
    [InlineData("179.99")]
    [InlineData("0")]
    [InlineData("360.001")]
    [InlineData("a weekend")]
    public async Task A_weekend_rate_is_an_amount_of_at_least_the_day_rate(string weekend)
    {
        var s = await StockAsync();
        var list = await Api.CreatePriceListAsync("North 2027", s.World.North, March);
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var response = await client.SendJsonAsync(
            HttpMethod.Put,
            $"/api/price-lists/{list.Id}/rates",
            new { rates = new[] { RateInput(s.Mini), RateInput(s.Midi, day: "180", weekend: weekend) } },
            HttpTestExtensions.ETagOf(list.RowVersion));

        await AssertFieldError(response, "rates[1].weekendRate");
    }

    [Theory]
    [InlineData("2160.01")]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("1800.123")]
    public async Task A_long_term_rate_is_an_amount_above_0_of_at_most_the_month_rate(string longTerm)
    {
        var s = await StockAsync();
        var list = await Api.CreatePriceListAsync("North 2027", s.World.North, March);
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var response = await client.SendJsonAsync(
            HttpMethod.Put,
            $"/api/price-lists/{list.Id}/rates",
            new { rates = new[] { RateInput(s.Mini), RateInput(s.Midi, month: "2160", longTerm: longTerm) } },
            HttpTestExtensions.ETagOf(list.RowVersion));

        await AssertFieldError(response, "rates[1].longTermRate");
    }

    [Fact]
    public async Task A_half_day_may_cost_as_much_as_a_day_a_weekend_a_day_a_long_term_month_a_month_and_a_minimum_charge_zero()
    {
        var s = await StockAsync();
        var list = await Api.CreatePriceListAsync("North 2027", s.World.North, March);
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var response = await client.SendJsonAsync(
            HttpMethod.Put,
            $"/api/price-lists/{list.Id}/rates",
            new { rates = new[] { RateInput(s.Mini, day: "180", minimum: "0", halfDay: "180", weekend: "180", longTerm: "2160") } },
            HttpTestExtensions.ETagOf(list.RowVersion));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Rates_name_products_that_exist_once_each()
    {
        var s = await StockAsync();
        var list = await Api.CreatePriceListAsync("North 2027", s.World.North, March);
        using var client = await SignedInClientAsync(TestData.AdminEmail);
        var url = $"/api/price-lists/{list.Id}/rates";
        var etag = HttpTestExtensions.ETagOf(list.RowVersion);

        var unknown = await client.SendJsonAsync(
            HttpMethod.Put, url, new { rates = new[] { RateInput(s.Mini), new { productId = s.Retired.Id + 100, dayRate = "1", weekRate = "1", monthRate = "1", minimumCharge = "0" } } }, etag);
        var twice = await client.SendJsonAsync(HttpMethod.Put, url, new { rates = new[] { RateInput(s.Mini), RateInput(s.Midi), RateInput(s.Mini) } }, etag);
        var zero = await client.SendJsonAsync(
            HttpMethod.Put, url, new { rates = new[] { new { productId = 0, dayRate = "1", weekRate = "1", monthRate = "1", minimumCharge = "0" } } }, etag);

        await AssertFieldError(unknown, "rates[1].productId");
        await AssertFieldError(twice, "rates[2].productId");
        await AssertFieldError(zero, "rates[0].productId");
        Assert.Equal(0, await Api.QueryAsync(db => db.Set<PriceRate>().CountAsync(Ct)));
    }

    [Fact]
    public async Task Saving_rates_needs_the_current_version_and_a_list_that_exists()
    {
        var s = await StockAsync();
        var list = await Api.CreatePriceListAsync("North 2027", s.World.North, March);
        using var client = await SignedInClientAsync(TestData.AdminEmail);
        var url = $"/api/price-lists/{list.Id}/rates";
        var body = new { rates = new[] { RateInput(s.Mini) } };
        Assert.Equal(HttpStatusCode.OK, (await client.SendJsonAsync(HttpMethod.Put, url, body, HttpTestExtensions.ETagOf(list.RowVersion))).StatusCode);

        var stale = await client.SendJsonAsync(HttpMethod.Put, url, new { rates = Array.Empty<object>() }, HttpTestExtensions.ETagOf(list.RowVersion));
        var missingVersion = await client.SendJsonAsync(HttpMethod.Put, url, body);
        var missingList = await client.SendJsonAsync(HttpMethod.Put, $"/api/price-lists/{list.Id + 1}/rates", body, HttpTestExtensions.ETagOf(list.RowVersion));

        await AssertProblem(stale, HttpStatusCode.PreconditionFailed, "STALE_VERSION");
        await AssertProblem(missingVersion, (HttpStatusCode)428, "VERSION_REQUIRED");
        await AssertProblem(missingList, HttpStatusCode.NotFound, "NOT_FOUND");
        Assert.Equal(1, await Api.QueryAsync(db => db.Set<PriceRate>().CountAsync(Ct)));
    }

    [Fact]
    public async Task An_admin_renames_a_list_and_moves_its_start_but_not_onto_another_version()
    {
        var s = await StockAsync();
        var list = await Api.CreatePriceListAsync("North 2027", s.World.North, March);
        await Api.CreatePriceListAsync("North 2027 B", s.World.North, March.AddMonths(6));
        using var client = await SignedInClientAsync(TestData.AdminEmail);
        var url = $"/api/price-lists/{list.Id}";

        var taken = await client.SendJsonAsync(HttpMethod.Put, url, new { name = "North", validFrom = "2027-09-01" }, HttpTestExtensions.ETagOf(list.RowVersion));
        var moved = await (await client.SendJsonAsync(
                HttpMethod.Put, url, new { name = " North early 2027 ", validFrom = "2027-02-15" }, HttpTestExtensions.ETagOf(list.RowVersion)))
            .ReadOkJsonAsync<PriceListResponse>();
        var stale = await client.SendJsonAsync(HttpMethod.Put, url, new { name = "North", validFrom = "2027-02-15" }, HttpTestExtensions.ETagOf(list.RowVersion));
        var missingVersion = await client.SendJsonAsync(HttpMethod.Put, url, new { name = "North", validFrom = "2027-02-15" });

        await AssertFieldError(taken, "validFrom");
        Assert.Equal(("North early 2027", new DateOnly(2027, 2, 15), s.World.North.Id), (moved.Name, moved.ValidFrom, moved.RegionId));
        await AssertProblem(stale, HttpStatusCode.PreconditionFailed, "STALE_VERSION");
        await AssertProblem(missingVersion, (HttpStatusCode)428, "VERSION_REQUIRED");
    }

    [Fact]
    public async Task A_copy_starts_a_later_version_with_the_same_region_currency_and_rates()
    {
        var s = await StockAsync();
        var list = await Api.CreatePriceListAsync(
            "Australia 2027", s.World.Australia, March, rates: [Rate(s.Mini, 210, halfDay: 120, minimum: 100, weekend: 420, longTerm: 2100), Rate(s.Loader, 160)]);
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var response = await client.SendJsonAsync(
            HttpMethod.Post, $"/api/price-lists/{list.Id}/copy", new { name = " Australia 2028 ", validFrom = "2028-01-01" });

        var copy = await response.ReadOkJsonAsync<PriceListResponse>(HttpStatusCode.Created);
        Assert.NotEqual(list.Id, copy.Id);
        Assert.Equal(
            ("Australia 2028", s.World.Australia.Id, "Australia", Currency.AUD, new DateOnly(2028, 1, 1)),
            (copy.Name, copy.RegionId, copy.RegionName, copy.Currency, copy.ValidFrom));
        Assert.Equal(new ProductRates("120.00", "210.00", "840.00", "2520.00", "100.00", "420.00", "2100.00"), copy.Rows.Single(r => r.Sku == "EXC-17").Rates);
        Assert.Equal("160.00", copy.Rows.Single(r => r.Sku == "LDR-10").Rates?.DayRate);
        Assert.Equal($"/api/price-lists/{copy.Id}", response.Headers.Location?.ToString());
        Assert.Equal(2, await Api.QueryAsync(db => db.Set<PriceRate>().CountAsync(r => r.PriceListId == list.Id, Ct)));
    }

    [Fact]
    public async Task A_copy_starts_after_its_source_on_a_free_date()
    {
        var s = await StockAsync();
        var list = await Api.CreatePriceListAsync("Default", null, March);
        await Api.CreatePriceListAsync("Default B", null, March.AddMonths(6));
        using var client = await SignedInClientAsync(TestData.AdminEmail);
        var url = $"/api/price-lists/{list.Id}/copy";

        var sameDay = await client.SendJsonAsync(HttpMethod.Post, url, new { name = "Copy", validFrom = "2027-03-01" });
        var earlier = await client.SendJsonAsync(HttpMethod.Post, url, new { name = "Copy", validFrom = "2027-01-01" });
        var taken = await client.SendJsonAsync(HttpMethod.Post, url, new { name = "Copy", validFrom = "2027-09-01" });
        var missing = await client.SendJsonAsync(HttpMethod.Post, $"/api/price-lists/{list.Id + 5}/copy", new { name = "Copy", validFrom = "2028-01-01" });

        await AssertFieldError(sameDay, "validFrom");
        await AssertFieldError(earlier, "validFrom");
        await AssertFieldError(taken, "validFrom");
        await AssertProblem(missing, HttpStatusCode.NotFound, "NOT_FOUND");
        Assert.Equal(2, await Api.QueryAsync(db => db.Set<PriceList>().CountAsync(Ct)));
    }

    public static TheoryData<Action<PriceRate>> BrokenRates() => new()
    {
        r => r.DayRate = 0,
        r => r.WeekRate = -1,
        r => r.MonthRate = 0,
        r => r.MinimumCharge = -0.01m,
        r => r.HalfDayRate = 0,
        r => r.HalfDayRate = r.DayRate + 0.01m,
        r => r.WeekendRate = r.DayRate - 0.01m,
        r => r.WeekendRate = 0,
        r => r.LongTermRate = 0,
        r => r.LongTermRate = r.MonthRate + 0.01m,
    };

    [Theory]
    [MemberData(nameof(BrokenRates))]
    public async Task The_database_refuses_a_rate_that_breaks_a_rule(Action<PriceRate> breakIt)
    {
        var s = await StockAsync();
        var rate = Rate(s.Mini, 180, halfDay: 100);
        breakIt(rate);

        var error = await Assert.ThrowsAsync<DbUpdateException>(() => Api.CreatePriceListAsync("North", s.World.North, March, rates: [rate]));

        Assert.Contains("CK_PriceRates_Amounts", error.InnerException?.Message, StringComparison.Ordinal);
    }
}
