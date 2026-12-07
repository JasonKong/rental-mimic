using System.Net;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Modules.Customers;
using RentalMimic.IntegrationTests.Infrastructure;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Customers;

public sealed class CustomerTests(ApiFactory api) : ApiTest(api)
{
    [Fact]
    public async Task Staff_add_a_walk_in_customer_whose_code_comes_from_its_id()
    {
        var world = await Api.CreateWorldAsync();
        using var client = await SignedInClientAsync(TestData.AucklandStaffEmail);

        var response = await client.SendJsonAsync(
            HttpMethod.Post, "/api/customers", new { name = "  Ana Lee ", type = "WalkIn", phone = " 021 555 0101 ", email = "" });

        var created = await response.ReadOkJsonAsync<CustomerResponse>(HttpStatusCode.Created);
        Assert.Equal(
            new CustomerResponse(created.Id, CustomerCode.For(created.Id), "Ana Lee", CustomerType.WalkIn, 0, null, "021 555 0101", true, created.Version, OnlineLogin: null),
            created);
        Assert.Equal($"/api/customers/{created.Id}", response.Headers.Location?.ToString());
        Assert.Equal($"\"{created.Version}\"", response.Headers.ETag?.ToString());
        var stored = await Api.QueryAsync(db => db.Set<Customer>().SingleAsync(c => c.Id == created.Id, Ct));
        Assert.Equal((ApiFactory.StartTime, world.AucklandStaff.Id), (stored.CreatedAt, stored.CreatedBy));
    }

    [Fact]
    public async Task Codes_are_padded_to_five_digits_and_grow_past_99999()
    {
        await Api.CreateWorldAsync();
        await Api.QueryAsync(db => db.Database.ExecuteSqlRawAsync("DBCC CHECKIDENT ('Customers', RESEED, 99998)", Ct));
        var first = await Api.CreateWalkInAsync("First");
        var second = await Api.CreateWalkInAsync("Second");
        var third = await Api.CreateWalkInAsync("Third");

        var codes = await Api.QueryAsync(db => db.Set<Customer>().OrderBy(c => c.Id).Select(c => new { c.Id, c.Code }).ToListAsync(Ct));

        Assert.All(codes, c => Assert.Equal(CustomerCode.For(c.Id), c.Code));
        Assert.Contains(codes, c => c.Id > 99999);
        Assert.Equal(("CUS-00042", "CUS-99999", "CUS-100000"), (CustomerCode.For(42), CustomerCode.For(99999), CustomerCode.For(100000)));
        Assert.Equal(CustomerCode.For(third.Id), third.Code);
        Assert.True(first.Id < second.Id && second.Id < third.Id);
    }

    [Fact]
    public async Task An_admin_adds_an_account_customer_with_a_discount()
    {
        await Api.CreateWorldAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var created = await (await client.SendJsonAsync(
                HttpMethod.Post,
                "/api/customers",
                new { name = "Harbour Builders", type = "Account", email = " accounts@harbour.example ", discountPercent = 12.5m }))
            .ReadOkJsonAsync<CustomerResponse>(HttpStatusCode.Created);

        Assert.Equal((CustomerType.Account, 12.5m, "accounts@harbour.example", (string?)null), (created.Type, created.DiscountPercent, created.Email, created.Phone));
    }

    [Theory]
    [InlineData(TestData.NorthManagerEmail)]
    [InlineData(TestData.AucklandStaffEmail)]
    public async Task Only_an_admin_gives_a_discount(string email)
    {
        await Api.CreateWorldAsync();
        using var client = await SignedInClientAsync(email);

        var response = await client.SendJsonAsync(
            HttpMethod.Post, "/api/customers", new { name = "Harbour Builders", type = "Account", email = "a@harbour.example", discountPercent = 5 });

        await AssertProblem(response, HttpStatusCode.Forbidden, "FORBIDDEN");
        Assert.Equal(0, await Api.QueryAsync(db => db.Set<Customer>().CountAsync(Ct)));
    }

    public static TheoryData<string, object> Invalid() => new()
    {
        { "name", new { name = " ", type = "WalkIn", phone = "021" } },
        { "name", new { name = new string('a', 101), type = "WalkIn", phone = "021" } },
        { "email", new { name = "Ana", type = "Account" } },
        { "email", new { name = "Ana", type = "Account", email = "  " } },
        { "email", new { name = "Ana", type = "Account", email = "not-an-email" } },
        { "email", new { name = "Ana", type = "Account", email = new string('a', 250) + "@x.example" } },
        { "phone", new { name = "Ana", type = "WalkIn" } },
        { "phone", new { name = "Ana", type = "WalkIn", phone = "call me" } },
        { "phone", new { name = "Ana", type = "WalkIn", phone = new string('1', 31) } },
        { "discountPercent", new { name = "Ana", type = "Account", email = "a@b.example", discountPercent = -1 } },
        { "discountPercent", new { name = "Ana", type = "Account", email = "a@b.example", discountPercent = 50.01m } },
        { "discountPercent", new { name = "Ana", type = "Account", email = "a@b.example", discountPercent = 10.125m } },
        { "discountPercent", new { name = "Ana", type = "WalkIn", phone = "021", discountPercent = 5 } },
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    public async Task Each_rule_is_a_field_error(string field, object body)
    {
        await Api.CreateWorldAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var response = await client.SendJsonAsync(HttpMethod.Post, "/api/customers", body);

        await AssertFieldError(response, field);
    }

    [Theory]
    [InlineData("Corporate")]
    [InlineData(1)]
    public async Task A_type_that_is_not_walk_in_or_account_is_a_bad_request(object type)
    {
        await Api.CreateWorldAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var response = await client.SendJsonAsync(HttpMethod.Post, "/api/customers", new { name = "Ana", type, phone = "021" });

        await AssertProblem(response, HttpStatusCode.BadRequest, "BAD_REQUEST");
    }

    [Fact]
    public async Task Account_customers_may_have_a_phone_and_walk_ins_an_email_and_the_discount_may_be_50_percent()
    {
        await Api.CreateWorldAsync();
        using var client = await SignedInClientAsync(TestData.AdminEmail);

        var account = await (await client.SendJsonAsync(
                HttpMethod.Post, "/api/customers", new { name = "Ridge Farms", type = "Account", email = "ops@ridge.example", phone = "+64 (9) 555-0102", discountPercent = 50 }))
            .ReadOkJsonAsync<CustomerResponse>(HttpStatusCode.Created);
        var walkIn = await (await client.SendJsonAsync(
                HttpMethod.Post, "/api/customers", new { name = "Sam Ng", type = "WalkIn", phone = "021 555 0103", email = "sam@example.com" }))
            .ReadOkJsonAsync<CustomerResponse>(HttpStatusCode.Created);

        Assert.Equal((50m, "+64 (9) 555-0102"), (account.DiscountPercent, account.Phone));
        Assert.Equal("sam@example.com", walkIn.Email);
    }

    [Fact]
    public async Task The_list_is_by_name_and_searches_code_name_email_and_phone()
    {
        await Api.CreateWorldAsync();
        var ridge = await Api.CreateAccountAsync("Ridge Farms", "ops@ridge.example", phone: "09 555 0110");
        var ana = await Api.CreateWalkInAsync("Ana Lee", "021 555 0111");
        var harbour = await Api.CreateAccountAsync("Harbour Builders", "accounts@harbour.example");
        var anaToo = await Api.CreateWalkInAsync("Ana Lee", "022 555 0112");
        using var client = await SignedInClientAsync(TestData.AucklandStaffEmail);

        async Task<List<int>> SearchAsync(string query) =>
            [.. (await (await client.SendJsonAsync(HttpMethod.Get, $"/api/customers{query}"))
                .ReadOkJsonAsync<PagedResult<CustomerSummary>>()).Items.Select(c => c.Id)];

        Assert.Equal([ana.Id, anaToo.Id, harbour.Id, ridge.Id], await SearchAsync(""));
        Assert.Equal([harbour.Id], await SearchAsync($"?q={harbour.Code}"));
        Assert.Equal([ana.Id, anaToo.Id], await SearchAsync("?q=ana%20LEE"));
        Assert.Equal([ridge.Id], await SearchAsync("?q=RIDGE.example"));
        Assert.Equal([anaToo.Id], await SearchAsync("?q=555%200112"));
        Assert.Equal([ridge.Id], await SearchAsync("?q=%20%200110%20"));
        Assert.Empty(await SearchAsync("?q=nobody"));
    }

    [Theory]
    [InlineData("?sort=name", "Ana Lee,Harbour Builders,Ridge Farms")]
    [InlineData("?sort=-name", "Ridge Farms,Harbour Builders,Ana Lee")]
    [InlineData("?sort=code", "Ridge Farms,Ana Lee,Harbour Builders")]
    [InlineData("?sort=-code", "Harbour Builders,Ana Lee,Ridge Farms")]
    public async Task Customers_sort_by_name_or_code_either_way(string query, string expected)
    {
        await Api.CreateWorldAsync();
        await Api.CreateAccountAsync("Ridge Farms", "ops@ridge.example");
        await Api.CreateWalkInAsync("Ana Lee");
        await Api.CreateAccountAsync("Harbour Builders", "accounts@harbour.example");
        using var client = await SignedInClientAsync(TestData.AucklandStaffEmail);

        var list = await (await client.SendJsonAsync(HttpMethod.Get, $"/api/customers{query}"))
            .ReadOkJsonAsync<PagedResult<CustomerSummary>>();

        Assert.Equal(expected, string.Join(',', list.Items.Select(c => c.Name)));
    }

    [Fact]
    public async Task An_unknown_sort_is_a_field_error()
    {
        await Api.CreateWorldAsync();
        using var client = await SignedInClientAsync(TestData.AucklandStaffEmail);

        await AssertFieldError(await client.SendJsonAsync(HttpMethod.Get, "/api/customers?sort=discount"), "sort");
    }

    [Fact]
    public async Task The_list_filters_by_type_and_active_and_pages()
    {
        await Api.CreateWorldAsync();
        var ana = await Api.CreateWalkInAsync("Ana Lee");
        var ben = await Api.CreateWalkInAsync("Ben Ito", isActive: false);
        var harbour = await Api.CreateAccountAsync("Harbour Builders", "accounts@harbour.example");
        var ridge = await Api.CreateAccountAsync("Ridge Farms", "ops@ridge.example", isActive: false);
        using var client = await SignedInClientAsync(TestData.AucklandStaffEmail);

        async Task<PagedResult<CustomerSummary>> ListAsync(string query) =>
            await (await client.SendJsonAsync(HttpMethod.Get, $"/api/customers{query}")).ReadOkJsonAsync<PagedResult<CustomerSummary>>();

        Assert.Equal([ana.Id, ben.Id], (await ListAsync("?type=WalkIn")).Items.Select(c => c.Id));
        Assert.Equal([harbour.Id, ridge.Id], (await ListAsync("?type=Account")).Items.Select(c => c.Id));
        Assert.Equal([ana.Id, harbour.Id], (await ListAsync("?active=true")).Items.Select(c => c.Id));
        Assert.Equal([ridge.Id], (await ListAsync("?type=Account&active=false")).Items.Select(c => c.Id));
        var page = await ListAsync("?page=2&pageSize=3");
        Assert.Equal((2, 3, 4), (page.Page, page.PageSize, page.Total));
        Assert.Equal([ridge.Id], page.Items.Select(c => c.Id));
        Assert.Equal(
            new CustomerSummary(harbour.Id, harbour.Code, "Harbour Builders", CustomerType.Account, 0, "accounts@harbour.example", null, true),
            (await ListAsync("?q=harbour")).Items.Single());
    }

    [Fact]
    public async Task A_customer_is_read_by_id_with_its_version()
    {
        await Api.CreateWorldAsync();
        var harbour = await Api.CreateAccountAsync("Harbour Builders", "accounts@harbour.example", 7.25m, "09 555 0120");
        using var client = await SignedInClientAsync(TestData.AucklandStaffEmail);

        var response = await client.SendJsonAsync(HttpMethod.Get, $"/api/customers/{harbour.Id}");
        var missing = await client.SendJsonAsync(HttpMethod.Get, $"/api/customers/{harbour.Id + 1}");

        var customer = await response.ReadOkJsonAsync<CustomerResponse>();
        Assert.Equal(
            new CustomerResponse(harbour.Id, CustomerCode.For(harbour.Id), "Harbour Builders", CustomerType.Account, 7.25m, "accounts@harbour.example", "09 555 0120", true, Convert.ToBase64String(harbour.RowVersion), OnlineLogin: null),
            customer);
        Assert.Equal(HttpTestExtensions.ETagOf(harbour.RowVersion), response.Headers.ETag?.ToString());
        await AssertProblem(missing, HttpStatusCode.NotFound, "NOT_FOUND");
    }

    [Fact]
    public async Task Staff_change_a_customer_but_keep_its_discount()
    {
        var world = await Api.CreateWorldAsync();
        var harbour = await Api.CreateAccountAsync("Harbour Builders", "accounts@harbour.example", 10);
        using var client = await SignedInClientAsync(TestData.AucklandStaffEmail);
        Api.Time.Advance(TimeSpan.FromHours(1));

        var response = await client.SendJsonAsync(
            HttpMethod.Put,
            $"/api/customers/{harbour.Id}",
            new { name = "Harbour Builders Ltd", type = "Account", email = "ap@harbour.example", phone = "09 555 0130", discountPercent = 10, isActive = false },
            HttpTestExtensions.ETagOf(harbour.RowVersion));

        var updated = await response.ReadOkJsonAsync<CustomerResponse>();
        Assert.Equal(
            ("Harbour Builders Ltd", "ap@harbour.example", "09 555 0130", 10m, false, harbour.Code),
            (updated.Name, updated.Email, updated.Phone, updated.DiscountPercent, updated.IsActive, updated.Code));
        Assert.NotEqual(Convert.ToBase64String(harbour.RowVersion), updated.Version);
        Assert.Equal($"\"{updated.Version}\"", response.Headers.ETag?.ToString());
        var stored = await Api.QueryAsync(db => db.Set<Customer>().SingleAsync(c => c.Id == harbour.Id, Ct));
        Assert.Equal((ApiFactory.StartTime.AddHours(1), world.AucklandStaff.Id), (stored.UpdatedAt, stored.UpdatedBy));
    }

    [Theory]
    [InlineData(TestData.NorthManagerEmail)]
    [InlineData(TestData.AucklandStaffEmail)]
    public async Task Only_an_admin_changes_a_discount(string email)
    {
        await Api.CreateWorldAsync();
        var harbour = await Api.CreateAccountAsync("Harbour Builders", "accounts@harbour.example", 10);
        using var client = await SignedInClientAsync(email);

        var response = await client.SendJsonAsync(
            HttpMethod.Put,
            $"/api/customers/{harbour.Id}",
            new { name = "Harbour Builders", type = "Account", email = "accounts@harbour.example", discountPercent = 15, isActive = true },
            HttpTestExtensions.ETagOf(harbour.RowVersion));

        await AssertProblem(response, HttpStatusCode.Forbidden, "FORBIDDEN");
        Assert.Equal(10m, await Api.QueryAsync(db => db.Set<Customer>().Where(c => c.Id == harbour.Id).Select(c => c.DiscountPercent).SingleAsync(Ct)));
    }

    [Fact]
    public async Task An_admin_changes_a_discount_and_turns_an_account_into_a_walk_in()
    {
        await Api.CreateWorldAsync();
        var harbour = await Api.CreateAccountAsync("Harbour Builders", "accounts@harbour.example", 10);
        using var client = await SignedInClientAsync(TestData.AdminEmail);
        var url = $"/api/customers/{harbour.Id}";

        var raised = await (await client.SendJsonAsync(
                HttpMethod.Put, url, new { name = "Harbour Builders", type = "Account", email = "accounts@harbour.example", discountPercent = 22.75m, isActive = true },
                HttpTestExtensions.ETagOf(harbour.RowVersion)))
            .ReadOkJsonAsync<CustomerResponse>();
        var walkInWithDiscount = await client.SendJsonAsync(
            HttpMethod.Put, url, new { name = "Harbour Builders", type = "WalkIn", phone = "021 555 0140", discountPercent = 22.75m, isActive = true },
            $"\"{raised.Version}\"");
        var walkIn = await (await client.SendJsonAsync(
                HttpMethod.Put, url, new { name = "Harbour Builders", type = "WalkIn", phone = "021 555 0140", discountPercent = 0, isActive = true },
                $"\"{raised.Version}\""))
            .ReadOkJsonAsync<CustomerResponse>();

        Assert.Equal(22.75m, raised.DiscountPercent);
        await AssertFieldError(walkInWithDiscount, "discountPercent");
        Assert.Equal((CustomerType.WalkIn, 0m, (string?)null, "021 555 0140"), (walkIn.Type, walkIn.DiscountPercent, walkIn.Email, walkIn.Phone));
    }

    [Fact]
    public async Task An_update_needs_the_current_version_and_a_customer_that_exists()
    {
        await Api.CreateWorldAsync();
        var ana = await Api.CreateWalkInAsync("Ana Lee");
        using var client = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var url = $"/api/customers/{ana.Id}";
        object Body(string name) => new { name, type = "WalkIn", phone = "021 555 0100", discountPercent = 0, isActive = true };
        var first = await client.SendJsonAsync(HttpMethod.Put, url, Body("Ana Li"), HttpTestExtensions.ETagOf(ana.RowVersion));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        var stale = await client.SendJsonAsync(HttpMethod.Put, url, Body("Ana Lu"), HttpTestExtensions.ETagOf(ana.RowVersion));
        var missingVersion = await client.SendJsonAsync(HttpMethod.Put, url, Body("Ana Lu"));
        var missingCustomer = await client.SendJsonAsync(
            HttpMethod.Put, $"/api/customers/{ana.Id + 1}", Body("Ana Lu"), HttpTestExtensions.ETagOf(ana.RowVersion));

        await AssertProblem(stale, HttpStatusCode.PreconditionFailed, "STALE_VERSION");
        await AssertProblem(missingVersion, (HttpStatusCode)428, "VERSION_REQUIRED");
        await AssertProblem(missingCustomer, HttpStatusCode.NotFound, "NOT_FOUND");
        Assert.Equal("Ana Li", await Api.QueryAsync(db => db.Set<Customer>().Where(c => c.Id == ana.Id).Select(c => c.Name).SingleAsync(Ct)));
    }

    public static TheoryData<Action<Customer>> Broken() => new()
    {
        c => c.DiscountPercent = 50.01m,
        c => c.DiscountPercent = -0.01m,
        c => (c.Type, c.Phone) = (CustomerType.WalkIn, "021"),
    };

    [Theory]
    [MemberData(nameof(Broken))]
    public async Task The_database_refuses_a_discount_out_of_range_or_on_a_walk_in(Action<Customer> breakIt)
    {
        await Api.CreateWorldAsync();
        var customer = new Customer { Name = "Harbour Builders", Type = CustomerType.Account, Email = "a@harbour.example", DiscountPercent = 10 };
        breakIt(customer);

        var error = await Assert.ThrowsAsync<DbUpdateException>(() => Api.SaveAsync(customer));

        Assert.Contains("CK_Customers_DiscountPercent", error.InnerException?.Message, StringComparison.Ordinal);
    }
}
