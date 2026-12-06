using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.IntegrationTests.Infrastructure;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Availability;

/// <summary>
/// The availability queries over one product with an hour of turnaround: three units in service at
/// Auckland (one more under repair), two at Hamilton and one in Sydney. Tomorrow, Tuesday 2 March,
/// EXC-0001 is held from 08:00 to 12:00 (blocked until 13:00) and EXC-0002 is under maintenance from
/// 13:00 to 17:00.
/// </summary>
public sealed class AvailabilityQueryTests(ApiFactory api) : HoldTestBase(api)
{
    private Product _product = null!;
    private Asset _first = null!;
    private Asset _second = null!;
    private Asset _third = null!;
    private Asset _underRepair = null!;
    private Booking _hold = null!;
    private Booking _maintenance = null!;
    private HttpClient _client = null!;

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        _product = await ProductAsync(turnaroundMinutes: 60);
        _first = await AssetAsync(_product, "EXC-0001");
        _second = await AssetAsync(_product, "EXC-0002");
        _third = await AssetAsync(_product, "EXC-0003");
        _underRepair = await AssetAsync(_product, "EXC-0004", status: AssetStatus.UnderRepair);
        await AssetAsync(_product, "EXC-0005", status: AssetStatus.Retired);
        await AssetAsync(_product, "EXC-0006", World.Hamilton);
        await AssetAsync(_product, "EXC-0007", World.Hamilton);
        await AssetAsync(_product, "EXC-0008", World.Sydney);
        _hold = await BookAsync(_first, BookingKind.Hold, Tomorrow8, "2027-03-02T12:00");
        _maintenance = await BookAsync(_second, BookingKind.Maintenance, "2027-03-02T13:00", Tomorrow17, note: "Annual service");
        _client = await ClientForAsync(Actor.Staff);
    }

    public override ValueTask DisposeAsync()
    {
        _client.Dispose();
        return base.DisposeAsync();
    }

    [Theory]
    [InlineData(Tomorrow8, Tomorrow17, new[] { "EXC-0003" })]
    [InlineData("2027-03-02T13:00", Tomorrow17, new[] { "EXC-0001", "EXC-0003" })]
    [InlineData("2027-03-02T07:00", "2027-03-02T07:59", new[] { "EXC-0002", "EXC-0003" })]
    [InlineData("2027-03-01T08:00", "2027-03-01T12:00", new[] { "EXC-0001", "EXC-0002", "EXC-0003" })]
    public async Task Availability_counts_the_units_in_service_without_a_conflicting_live_booking(
        string from, string to, string[] freeTags)
    {
        var availability = await GetAsync<AvailabilityResponse>($"/api/availability?branchId={World.Auckland.Id}&productId={_product.Id}&from={from}&to={to}");

        var tags = new Dictionary<int, string> { [_first.Id] = "EXC-0001", [_second.Id] = "EXC-0002", [_third.Id] = "EXC-0003" };
        Assert.Equal((3, freeTags.Length), (availability.InService, availability.Free));
        Assert.Equal(freeTags, availability.FreeAssetIds.Select(id => tags[id]));
        Assert.Equal(TimeSpan.FromHours(13), availability.From.Offset);
    }

    [Fact]
    public async Task An_expired_hold_is_free_again_and_a_released_booking_never_counts()
    {
        await BookAsync(_third, BookingKind.Order, Tomorrow8, Tomorrow17, status: BookingStatus.Released);
        Api.Time.Advance(HoldRules.Lifetime);

        var availability = await GetAsync<AvailabilityResponse>(
            $"/api/availability?branchId={World.Auckland.Id}&productId={_product.Id}&from={Tomorrow8}&to=2027-03-02T12:00");

        Assert.Equal(3, availability.Free);
    }

    [Fact]
    public async Task Search_gives_each_active_product_its_counts_with_its_own_turnaround()
    {
        var earthmoving = await Api.CreateCategoryAsync("Earthmoving");
        var loaders = await Api.CreateCategoryAsync("Loaders", earthmoving);
        var loader = await Api.CreateProductAsync(loaders, "SSL-18", "Skid steer loader 1.8 t", turnaroundMinutes: 0);
        var loaderUnit = await AssetAsync(loader, "LDR-0001");
        await BookAsync(loaderUnit, BookingKind.Hold, "2027-03-02T07:00", Tomorrow8, turnaround: 0);
        await Api.CreateProductAsync(loaders, "SSL-28", "Skid steer loader 2.8 t", isActive: false);

        // From 08:00 the loader, with no turnaround, is free; the excavator held until 12:00 is
        // blocked until 13:00, and the one under maintenance from 13:00 is not in the way.
        var all = await GetAsync<PagedResult<ProductAvailability>>(
            $"/api/availability/search?branchId={World.Auckland.Id}&from={Tomorrow8}&to=2027-03-02T12:00");
        var topLevel = await GetAsync<PagedResult<ProductAvailability>>(
            $"/api/availability/search?branchId={World.Auckland.Id}&categoryId={earthmoving.Id}&from={Tomorrow8}&to=2027-03-02T12:00");
        var byText = await GetAsync<PagedResult<ProductAvailability>>(
            $"/api/availability/search?branchId={World.Auckland.Id}&q=skid&from=2027-03-02T07:30&to={Tomorrow8}");

        Assert.Equal([("EXC-17", 3, 2), ("SSL-18", 1, 1)], all.Items.Select(p => (p.Sku, p.InService, p.Free)));
        Assert.Equal(2, all.Total);
        Assert.Equal(("SSL-18", 1, 1), topLevel.Items.Select(p => (p.Sku, p.InService, p.Free)).Single());
        Assert.Equal(("SSL-18", 1, 0), byText.Items.Select(p => (p.Sku, p.InService, p.Free)).Single());
    }

    [Fact]
    public async Task Search_pages_by_name()
    {
        for (var i = 1; i <= 3; i++)
        {
            await ProductAsync($"EXC-9{i}");
        }

        var page = await GetAsync<PagedResult<ProductAvailability>>(
            $"/api/availability/search?branchId={World.Auckland.Id}&from={Tomorrow8}&to={Tomorrow17}&page=2&pageSize=2");

        Assert.Equal((4, 2, 2), (page.Total, page.Page, page.PageSize));
        Assert.Equal(["EXC-92", "EXC-93"], page.Items.Select(p => p.Sku));
        Assert.All(page.Items, p => Assert.Equal((0, 0), (p.InService, p.Free)));
    }

    [Fact]
    public async Task Nearby_lists_the_other_active_branches_of_the_region_most_free_first()
    {
        var whangarei = await Api.CreateBranchAsync(World.North, "WHG01", "Whangarei");
        await Api.CreateBranchAsync(World.North, "KER01", "Kerikeri", isActive: false);
        var hamiltonUnit = await Api.QueryAsync(db => db.Set<Asset>().SingleAsync(a => a.AssetTag == "EXC-0006", Ct));
        await BookAsync(hamiltonUnit, BookingKind.Hold, Tomorrow8, Tomorrow17);

        var nearby = await GetAsync<List<BranchAvailability>>(
            $"/api/availability/nearby?productId={_product.Id}&branchId={World.Auckland.Id}&from={Tomorrow8}&to={Tomorrow17}");

        Assert.Equal(
            [("HAM01", 2, 1), ("WHG01", 0, 0)],
            nearby.Select(b => (b.Code, b.InService, b.Free)));
        Assert.Equal(whangarei.Id, nearby[1].BranchId);
    }

    [Fact]
    public async Task The_calendar_counts_units_free_for_each_open_day_s_whole_hours()
    {
        await Api.CloseAsync(World.Auckland, new DateOnly(2027, 3, 4), "Stocktake");

        // Ends at 07:00 on Wednesday, so its hour of turnaround runs into Wednesday's opening.
        await BookAsync(_third, BookingKind.Hold, "2027-03-02T16:00", "2027-03-03T07:00");

        var calendar = await GetAsync<AvailabilityCalendarResponse>(
            $"/api/availability/calendar?branchId={World.Auckland.Id}&productId={_product.Id}&month=2027-03");

        Assert.Equal(("2027-03", 3, 31), (calendar.Month, calendar.InService, calendar.Days.Count));
        var days = calendar.Days.ToDictionary(d => d.Date.Day);
        Assert.Equal((true, new TimeOnly(7, 0), new TimeOnly(17, 0), 0), (days[2].IsOpen, days[2].OpensAt, days[2].ClosesAt, days[2].Free));
        Assert.Equal(2, days[3].Free);
        Assert.Equal((false, "Stocktake", (int?)null), (days[4].IsOpen, days[4].ClosureReason, days[4].Free));
        Assert.Equal((true, 3), (days[5].IsOpen, days[5].Free));
        Assert.Equal((false, null, (int?)null), (days[7].IsOpen, days[7].ClosureReason, days[7].Free));
    }

    [Fact]
    public async Task The_timeline_shows_the_live_bookings_of_each_unit_that_is_not_retired()
    {
        await BookAsync(_third, BookingKind.Hold, "2027-03-09T08:00", "2027-03-09T12:00");
        await BookAsync(_third, BookingKind.Order, Tomorrow8, Tomorrow17, status: BookingStatus.Released);

        var timeline = await GetAsync<TimelineResponse>(
            $"/api/availability/timeline?branchId={World.Auckland.Id}&productId={_product.Id}&from=2027-03-01T00:00&to=2027-03-08T00:00");

        Assert.Equal(60, timeline.TurnaroundMinutes);
        Assert.Equal(
            [("EXC-0001", AssetStatus.InService, 1), ("EXC-0002", AssetStatus.InService, 1), ("EXC-0003", AssetStatus.InService, 0), ("EXC-0004", AssetStatus.UnderRepair, 0)],
            timeline.Assets.Select(a => (a.AssetTag, a.Status, a.Bookings.Count)));
        var hold = timeline.Assets[0].Bookings.Single();
        Assert.Equal((_hold.Id, _hold.GroupId, BookingKind.Hold), (hold.Id, hold.GroupId, hold.Kind));
        Assert.Equal(DateTimeOffset.Parse("2027-03-02T13:00+13:00"), hold.BlockedUntil);
        Assert.Equal(TimeSpan.FromHours(13), hold.StartAt.Offset);
        Assert.NotNull(hold.ExpiresAt);
        var maintenance = timeline.Assets[1].Bookings.Single();
        Assert.Equal((_maintenance.Id, BookingKind.Maintenance, "Annual service", (DateTimeOffset?)null), (maintenance.Id, maintenance.Kind, maintenance.Note, maintenance.ExpiresAt));
        Assert.Equal(_underRepair.Id, timeline.Assets[3].AssetId);
    }

    [Fact]
    public async Task A_booking_shows_on_the_timeline_while_its_turnaround_falls_in_the_period()
    {
        var timeline = await GetAsync<TimelineResponse>(
            $"/api/availability/timeline?branchId={World.Auckland.Id}&productId={_product.Id}&from=2027-03-02T12:30&to=2027-03-02T12:45");

        Assert.Equal([1, 0, 0, 0], timeline.Assets.Select(a => a.Bookings.Count));
    }

    public static TheoryData<string, string, string> BadQueries() => new()
    {
        { "/api/availability?branchId={a}&productId={p}&from=2027-03-02T08:00Z&to=2027-03-02T17:00", "from", HoldRules.LocalTimeMessage },
        { "/api/availability?branchId={a}&productId={p}&from=2027-03-02T08:00:30&to=2027-03-02T17:00", "from", HoldRules.LocalTimeMessage },
        { "/api/availability?branchId={a}&productId={p}&from=2027-03-02T08:00&to=2027-03-02T08:00", "to", "End after the start." },
        { "/api/availability?branchId={a}&productId={p}&from=2027-09-26T02:30&to=2027-09-26T08:00", "from", HoldRules.SkippedTimeMessage },
        { "/api/availability?branchId=999999&productId={p}&from=2027-03-02T08:00&to=2027-03-02T17:00", "branchId", "Choose a branch." },
        { "/api/availability?branchId={a}&productId=999999&from=2027-03-02T08:00&to=2027-03-02T17:00", "productId", "Choose a product." },
        { "/api/availability/search?branchId={a}&from=2027-03-02T08:00&to=2028-03-02T08:00", "to", "Cover at most 365 days." },
        { "/api/availability/nearby?branchId={a}&productId=999999&from=2027-03-02T08:00&to=2027-03-02T17:00", "productId", "Choose a product." },
        { "/api/availability/calendar?branchId={a}&productId={p}&month=2027-3", "month", "Give the month as yyyy-MM, such as 2027-03." },
        { "/api/availability/timeline?branchId={a}&productId={p}&from=2027-03-01T00:00&to=2027-04-01T00:01", "to", "Cover at most 31 days." },
    };

    [Theory]
    [MemberData(nameof(BadQueries))]
    public async Task Bad_queries_name_the_field(string url, string field, string message)
    {
        var response = await _client.GetAsync(Url(url), Ct);

        await AssertFieldError(response, field);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(message, json.RootElement.GetProperty("errors").GetProperty(field)[0].GetString());
    }

    public static TheoryData<string> Queries() => new()
    {
        "/api/availability?branchId={s}&productId={p}&from=2027-03-02T08:00&to=2027-03-02T17:00",
        "/api/availability/search?branchId={s}&from=2027-03-02T08:00&to=2027-03-02T17:00",
        "/api/availability/nearby?branchId={s}&productId={p}&from=2027-03-02T08:00&to=2027-03-02T17:00",
        "/api/availability/calendar?branchId={s}&productId={p}&month=2027-03",
        "/api/availability/timeline?branchId={s}&productId={p}&from=2027-03-02T08:00&to=2027-03-02T17:00",
    };

    [Theory]
    [MemberData(nameof(Queries))]
    public async Task Every_signed_in_user_may_read_availability_anywhere(string url)
    {
        using var anonymous = CreateClient();

        // Auckland staff, reading Sydney.
        var staff = await _client.GetAsync(Url(url), Ct);
        var signedOut = await anonymous.GetAsync(Url(url), Ct);

        await MatrixAssert.StatusAsync(staff, 200);
        await MatrixAssert.StatusAsync(signedOut, 401);
    }

    private string Url(string template) => template
        .Replace("{a}", World.Auckland.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
        .Replace("{s}", World.Sydney.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
        .Replace("{p}", _product.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);

    private async Task<T> GetAsync<T>(string url) => await (await _client.GetAsync(url, Ct)).ReadOkJsonAsync<T>();

    /// <summary>A booking written straight to the database, at New Zealand daylight time (March).</summary>
    private async Task<Booking> BookAsync(
        Asset asset,
        BookingKind kind,
        string start,
        string end,
        int turnaround = 60,
        BookingStatus status = BookingStatus.Active,
        string? note = null)
    {
        var startAt = DateTimeOffset.Parse($"{start}+13:00", System.Globalization.CultureInfo.InvariantCulture);
        var endAt = DateTimeOffset.Parse($"{end}+13:00", System.Globalization.CultureInfo.InvariantCulture);
        var booking = new Booking
        {
            GroupId = Guid.CreateVersion7(),
            AssetId = asset.Id,
            Kind = kind,
            StartAt = startAt,
            EndAt = endAt,
            BlockedUntil = kind == BookingKind.Maintenance ? endAt : endAt.AddMinutes(turnaround),
            Status = status,
            ExpiresAt = kind == BookingKind.Hold ? Api.Time.GetUtcNow() + HoldRules.Lifetime : null,
            Note = note,
        };
        await Api.SaveAsync(booking);
        return booking;
    }
}
