using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RentalMimic.Api.Infrastructure;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Infrastructure.Storage;
using RentalMimic.Api.Modules.Auth;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Modules.Customers;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Pricing;
using RentalMimic.Api.Modules.Shop;
using RentalMimic.Api.Modules.Transfers;
using RentalMimic.Api.Seed;
using RentalMimic.IntegrationTests.Infrastructure;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Seed;

public sealed class SeedTests(ApiFactory api) : ApiTest(api)
{
    /// <summary>Two holidays for every branch, plus one closure for one branch in each region.</summary>
    private const int ExpectedClosures = 7 * 2 + 4;

    private static readonly int ExpectedStatusChanges = CatalogueSeedData.Assets.Count(a => a.Status != AssetStatus.InService);

    /// <summary>The open repairs of the units seeded under repair, and the closed repairs of the history (M20).</summary>
    private static readonly int ExpectedRepairs = CatalogueSeedData.Assets.Count(a => a.Status == AssetStatus.UnderRepair)
        + CatalogueSeedData.Assets.Count(a => a.Status == AssetStatus.InService && RepairSeedData.ClosedRepairOf(a.AssetTag) is not null);

    /// <summary>The services of the history: units that are not retired, of a product with a schedule, that the history says were serviced.</summary>
    private static readonly int ExpectedServices = CatalogueSeedData.Assets
        .Where(a => a.Status != AssetStatus.Retired)
        .Join(CatalogueSeedData.Products.Where(p => p.ServiceIntervalDays is not null), a => a.Sku, p => p.Sku, (a, p) => (a.AssetTag, Interval: p.ServiceIntervalDays!.Value))
        .Count(u => RepairSeedData.DaysSinceServiceOf(u.AssetTag, u.Interval) is not null);

    /// <summary>How a seeded order's check-in records a damaged unit's status change.</summary>
    private const string DamagedPrefix = "Returned damaged on ";

    [Fact]
    public async Task Seeding_an_empty_database_adds_the_made_up_company()
    {
        var result = await SeedAsync();

        Assert.Equal(
            new SeedResult(
                Regions: 4, Branches: 7, OpeningHours: 7 * 6, Closures: ExpectedClosures, Users: 14,
                Categories: 12, Products: 60, Assets: 600, StatusChanges: ExpectedStatusChanges,
                MaintenanceBlocks: AvailabilitySeedData.Maintenance.Count, Customers: 48, CustomerLogins: 1, PriceLists: 4 + 2, PriceRates: 60 + 60 + 60 + 58 + 12 + 8,
                Orders: 7 * OrderSeedData.Orders.Count + 1, Transfers: 3 * TransferSeedData.Transfers.Count, Images: 60,
                Repairs: ExpectedRepairs + (7 * 2), Services: ExpectedServices),
            result);
        var counts = await CountsAsync();
        Assert.Equal((4, 7, 42, ExpectedClosures, 14), (counts.Regions, counts.Branches, counts.Hours, counts.Closures, counts.Users));

        var sydney = await Api.QueryAsync(db => db.Set<Branch>().Include(b => b.Region).Include(b => b.OpeningHours)
            .SingleAsync(b => b.Code == "SYD01", Ct));
        Assert.Equal(("Australia/Sydney", Currency.AUD, 0.10m), (sydney.TimeZoneId, sydney.Region.Currency, sydney.Region.TaxRate));
        Assert.DoesNotContain(sydney.OpeningHours, h => h.DayOfWeek == DayOfWeek.Sunday);
    }

    [Fact]
    public async Task Seeding_an_empty_database_adds_the_made_up_catalogue()
    {
        await SeedAsync();

        var topLevel = await Api.QueryAsync(db => db.Set<Category>().Where(c => c.ParentId == null)
            .OrderBy(c => c.SortOrder).Select(c => c.Name).ToListAsync(Ct));
        Assert.Equal(["Earthmoving", "Access", "Power and air", "Site equipment"], topLevel);
        var excavators = await Api.QueryAsync(db => db.Set<Category>().Include(c => c.Products)
            .SingleAsync(c => c.Name == "Excavators", Ct));
        Assert.Equal(0, excavators.SortOrder);
        Assert.Equal(8, excavators.Products.Count);

        var mini = await Api.QueryAsync(db => db.Set<Product>().SingleAsync(p => p.Sku == "EXC-17", Ct));
        Assert.Equal(("Mini excavator 1.7 t", 90, true), (mini.Name, mini.TurnaroundMinutes, mini.IsActive));
        Assert.Equal([new ProductSpec("Operating weight", "1.7 t"), new ProductSpec("Power", "Diesel")], mini.Specs);

        // The seeded orders send up to one returned unit per branch for repair.
        var damaged = await Api.QueryAsync(db => db.Set<AssetStatusChange>()
            .Where(c => c.Reason.StartsWith(DamagedPrefix)).Select(c => c.AssetId).Distinct().ToListAsync(Ct));
        var statuses = await Api.QueryAsync(db => db.Set<Asset>().Where(a => !damaged.Contains(a.Id)).GroupBy(a => a.Status)
            .Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, Ct));
        Assert.InRange(damaged.Count, 1, 7);
        Assert.Equal(
            CatalogueSeedData.Assets.Where(a => a.Status == AssetStatus.InService).Count() - damaged.Count,
            statuses[AssetStatus.InService]);
        Assert.Equal(
            CatalogueSeedData.Assets.Where(a => a.Status != AssetStatus.InService).CountBy(a => a.Status).OrderBy(kv => kv.Key),
            statuses.Where(kv => kv.Key != AssetStatus.InService).OrderBy(kv => kv.Key));
    }

    [Fact]
    public async Task Seeding_an_empty_database_adds_customers_and_price_lists()
    {
        await SeedAsync();

        var customers = await Api.QueryAsync(db => db.Set<Customer>().ToListAsync(Ct));
        Assert.Equal(PricingSeedData.Customers.Select(c => c.Name).Order(), customers.Select(c => c.Name).Order());
        Assert.All(customers, c => Assert.Equal($"CUS-{c.Id:D5}", c.Code));
        Assert.Equal(2, customers.Count(c => !c.IsActive));

        var lists = await Api.QueryAsync(db => db.Set<PriceList>().Include(l => l.Region).Include(l => l.Rates)
            .Where(l => l.CustomerId == null).OrderBy(l => l.Id).ToListAsync(Ct));
        Assert.Equal(
            [("Default 2026", null, Currency.NZD, 60), ("Australia 2026", "AUS", Currency.AUD, 60), ("North 2026", "NTH", Currency.NZD, 60), ("North from July 2027", "NTH", Currency.NZD, 58)],
            lists.Select(l => (l.Name, l.Region?.Code, l.Currency, l.Rates.Count)));
        var mini = await Api.QueryAsync(db => db.Set<Product>().Where(p => p.Sku == "EXC-17").Select(p => p.Id).SingleAsync(Ct));
        var northRate = lists[2].Rates.Single(r => r.ProductId == mini);
        Assert.Equal((168m, 672m, 2016m), (northRate.DayRate, northRate.WeekRate, northRate.MonthRate));
    }

    /// <summary>
    /// Every list has a weekend at two days for products under 300 a day, and a long-term rate of
    /// ten days for products from 100 a day (M9); North's lists adjust them with the others.
    /// </summary>
    [Theory]
    [InlineData("Default 2026", "EXC-17", "160", "320", "1600")]
    [InlineData("Default 2026", "GNP-2", "60", "120", null)]
    [InlineData("Default 2026", "EXC-300", "573", null, "5730")]
    [InlineData("Australia 2026", "EXC-17", "152", "304", "1520")]
    [InlineData("North 2026", "EXC-17", "168", "336", "1680")]
    public async Task Seeded_lists_have_weekend_and_long_term_rates(string list, string sku, string day, string? weekend, string? longTerm)
    {
        await SeedAsync();

        var rates = await RatesAsync();

        var rate = rates.Single(r => r.List == list && r.Sku == sku).Rate;
        Assert.Equal((Amount(day), Amount(weekend), Amount(longTerm)), (rate.DayRate, rate.WeekendRate, rate.LongTermRate));
        Assert.All(
            rates.Where(r => r.List == "Default 2026").Select(r => r.Rate),
            r => Assert.Equal((r.DayRate < 300, r.DayRate >= 100), (r.WeekendRate == r.DayRate * 2, r.LongTermRate == r.DayRate * 10)));

        static decimal? Amount(string? value) => value is null ? null : decimal.Parse(value, CultureInfo.InvariantCulture);
    }

    [Fact]
    public async Task Seeding_an_empty_database_adds_two_customers_own_lists()
    {
        await SeedAsync();

        var lists = await Api.QueryAsync(db => db.Set<PriceList>().Include(l => l.Customer)
            .Where(l => l.CustomerId != null).OrderBy(l => l.Id).ToListAsync(Ct));
        Assert.Equal(
            [
                ("Totara Earthworks Ltd 2026", "Totara Earthworks Ltd", 20m, Currency.NZD, new DateOnly(2026, 1, 1)),
                ("Basalt Civil Ltd 2026", "Basalt Civil Ltd", 0m, Currency.NZD, new DateOnly(2026, 1, 1)),
            ],
            lists.Select(l => (l.Name, l.Customer!.Name, l.Customer.DiscountPercent, l.Currency, l.ValidFrom)));
        var rates = await RatesAsync();
        Assert.Equal(
            ["CTL-26", "EXC-130", "EXC-17", "EXC-200", "EXC-27", "EXC-300", "EXC-35", "EXC-55", "EXC-80", "SSL-18", "SSL-28", "SSL-35"],
            rates.Where(r => r.List == lists[0].Name).Select(r => r.Sku).Order(StringComparer.Ordinal));
        Assert.Equal(
            ["KBL-12", "KBL-16", "KBL-20", "TBL-18", "TBL-26", "TBL-40", "TRB-12", "TRB-15"],
            rates.Where(r => r.List == lists[1].Name).Select(r => r.Sku).Order(StringComparer.Ordinal));

        // 10 % and 15 % below the default list, every rate, to the cent.
        var defaults = rates.Where(r => r.List == "Default 2026").ToDictionary(r => r.Sku, r => Card(r.Rate));
        foreach (var (list, percent) in lists.Zip([-10m, -15m]))
        {
            Assert.All(
                rates.Where(r => r.List == list.Name),
                r => Assert.Equal(RateAdjustment.Apply(defaults[r.Sku], percent), Card(r.Rate)));
        }

        var mini = rates.Single(r => r.List == lists[0].Name && r.Sku == "EXC-17").Rate;
        Assert.Equal((144m, 288m, 1440m), (mini.DayRate, mini.WeekendRate, mini.LongTermRate));
    }

    [Fact]
    public async Task Every_seeded_category_product_and_branch_has_a_slug_from_its_name()
    {
        await SeedAsync();

        var names = await Api.QueryAsync(async db =>
            (await db.Set<Category>().Select(c => new { c.Name, c.Slug }).ToListAsync(Ct))
            .Concat(await db.Set<Product>().Select(p => new { p.Name, p.Slug }).ToListAsync(Ct))
            .Concat(await db.Set<Branch>().Select(b => new { b.Name, b.Slug }).ToListAsync(Ct))
            .ToList());

        Assert.Equal(12 + 60 + 7, names.Count);
        Assert.All(names, row => Assert.StartsWith(Slugs.From(row.Name), row.Slug, StringComparison.Ordinal));
        Assert.All(names, row => Assert.True(Slugs.IsValid(row.Slug), row.Slug));
    }

    [Fact]
    public async Task Every_seeded_product_has_a_drawn_picture_that_is_a_whole_PNG()
    {
        await SeedAsync();

        var pictures = await Api.QueryAsync(db => db.Set<ProductImage>().ToListAsync(Ct));

        Assert.Equal(60, pictures.Select(p => p.ProductId).Distinct().Count());
        Assert.Equal(60, pictures.Select(p => p.Key).Distinct().Count());
        foreach (var picture in pictures)
        {
            await using var stored = await Api.Images.OpenAsync(picture.Key, Ct);
            var bytes = await ReadAllAsync(Assert.IsType<MemoryStream>(stored));
            Assert.Equal(new ImageInfo("image/png", 480, 360), ImageHeader.Read(bytes));
            Assert.Equal((480, 360, bytes.Length, 0), (picture.Width, picture.Height, picture.ByteSize, picture.SortOrder));
            Assert.StartsWith("A simple drawing standing in for a photo of the ", picture.AltText, StringComparison.Ordinal);
            AssertWholePng(bytes, 480, 360);
        }
    }

    /// <summary>Every chunk's CRC holds, and the image data inflates to one filter byte and three bytes a pixel for each row.</summary>
    private static void AssertWholePng(byte[] bytes, int width, int height)
    {
        var position = 8;
        using var data = new MemoryStream();
        while (position < bytes.Length)
        {
            var length = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(position));
            var type = System.Text.Encoding.ASCII.GetString(bytes, position + 4, 4);
            var crc = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(position + 8 + length));
            Assert.Equal(Crc32(bytes.AsSpan(position + 4, 4 + length)), crc);
            if (type == "IDAT")
            {
                data.Write(bytes, position + 8, length);
            }

            position += 12 + length;
        }

        data.Position = 0;
        using var inflated = new MemoryStream();
        using (var zlib = new System.IO.Compression.ZLibStream(data, System.IO.Compression.CompressionMode.Decompress))
        {
            zlib.CopyTo(inflated);
        }

        Assert.Equal((width * 3 + 1) * height, inflated.Length);
    }

    private static uint Crc32(ReadOnlySpan<byte> bytes)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in bytes)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++)
            {
                crc = (crc & 1) != 0 ? 0xEDB88320u ^ (crc >> 1) : crc >> 1;
            }
        }

        return crc ^ 0xFFFFFFFFu;
    }

    private static async Task<byte[]> ReadAllAsync(Stream stream)
    {
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy, Ct);
        return copy.ToArray();
    }

    [Fact]
    public async Task Every_active_product_has_a_price_at_every_active_branch()
    {
        await SeedAsync();
        var branches = await Api.QueryAsync(db => db.Set<Branch>().Where(b => b.IsActive).Select(b => b.Id).ToListAsync(Ct));
        var products = await Api.QueryAsync(db => db.Set<Product>().Where(p => p.IsActive).Select(p => p.Id).ToListAsync(Ct));
        var customer = await Api.QueryAsync(db => db.Set<Customer>().Where(c => c.IsActive && c.DiscountPercent > 0).Select(c => c.Id).FirstAsync(Ct));
        var today = DateOnly.FromDateTime(Api.Time.GetUtcNow().UtcDateTime);

        await using var scope = Api.Services.CreateAsyncScope();
        var pricing = scope.ServiceProvider.GetRequiredService<IPricingService>();
        foreach (var branch in branches)
        {
            foreach (var chunk in products.Chunk(QuoteRules.MaxLines))
            {
                var result = await pricing.QuoteAsync(
                    new QuoteQuery(
                        branch,
                        today.AddDays(1).ToDateTime(new TimeOnly(8, 0)),
                        today.AddDays(3).ToDateTime(new TimeOnly(17, 0)),
                        [.. chunk.Select(id => new QuoteLineRequest(id, 1))],
                        customer),
                    Ct);

                var priced = Assert.IsType<QuoteResult.Priced>(result);
                Assert.True(priced.Quote.Quote.Total > 0);
                Assert.True(priced.Quote.Quote.Discount > 0);
            }
        }

        Assert.Equal(7, branches.Count);
    }

    [Fact]
    public async Task Every_asset_out_of_service_has_its_status_change_by_the_admin()
    {
        await SeedAsync();

        var adminId = await Api.QueryAsync(db => db.Users.Where(u => u.Email == SeedData.AdminEmail).Select(u => u.Id).SingleAsync(Ct));
        var changes = await Api.QueryAsync(db => db.Set<AssetStatusChange>()
            .Where(c => !c.Reason.StartsWith(DamagedPrefix))
            .Join(db.Set<Asset>(), c => c.AssetId, a => a.Id, (c, a) => new { c, a.Status })
            .Where(x => x.Status != AssetStatus.InService && !db.Set<Repair>().Any(r => r.AssetId == x.c.AssetId && r.Status == RepairStatus.Closed))
            .ToListAsync(Ct));
        Assert.Equal(ExpectedStatusChanges, changes.Count);
        var now = Api.Time.GetUtcNow();
        Assert.All(changes, x =>
        {
            Assert.Equal((AssetStatus.InService, x.Status, adminId), (x.c.FromStatus, x.c.ToStatus, x.c.By));
            Assert.InRange(x.c.At, now.AddDays(-21), now.AddHours(-1));
        });
    }

    [Fact]
    public async Task Seeding_blocks_some_assets_for_maintenance_over_the_coming_weeks()
    {
        await SeedAsync();

        var blocks = await Api.QueryAsync(db => db.Set<Booking>()
            .Where(b => b.Kind == BookingKind.Maintenance && b.Purpose == null)
            .Join(db.Set<Asset>(), b => b.AssetId, a => a.Id, (b, a) => new { Booking = b, a.AssetTag, a.Status, a.BranchId })
            .Join(db.Set<Branch>(), x => x.BranchId, br => br.Id, (x, br) => new { x.Booking, x.AssetTag, x.Status, br.TimeZoneId })
            .ToListAsync(Ct));
        var seeds = AvailabilitySeedData.Maintenance.ToDictionary(m => m.AssetTag);
        Assert.InRange(seeds.Count, 20, 40);
        Assert.Equal(seeds.Keys.Order(), blocks.Select(b => b.AssetTag).Order());
        Assert.Equal(blocks.Count, blocks.Select(b => b.Booking.GroupId).Distinct().Count());
        Assert.All(blocks, x =>
        {
            var seed = seeds[x.AssetTag];
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(Api.Time.GetUtcNow(), TimeZoneInfo.FindSystemTimeZoneById(x.TimeZoneId)).DateTime);
            var start = TimeZoneInfo.ConvertTime(x.Booking.StartAt, TimeZoneInfo.FindSystemTimeZoneById(x.TimeZoneId));
            var end = TimeZoneInfo.ConvertTime(x.Booking.EndAt, TimeZoneInfo.FindSystemTimeZoneById(x.TimeZoneId));
            Assert.Equal(AssetStatus.InService, x.Status);
            Assert.Equal((BookingKind.Maintenance, BookingStatus.Active, null), (x.Booking.Kind, x.Booking.Status, x.Booking.ExpiresAt));
            Assert.Equal((today.AddDays(seed.DaysAhead), new TimeOnly(8, 0)), (DateOnly.FromDateTime(start.DateTime), TimeOnly.FromDateTime(start.DateTime)));
            Assert.Equal((today.AddDays(seed.DaysAhead + seed.Days - 1), new TimeOnly(17, 0)), (DateOnly.FromDateTime(end.DateTime), TimeOnly.FromDateTime(end.DateTime)));
            Assert.Equal((x.Booking.EndAt, seed.Note), (x.Booking.BlockedUntil, x.Booking.Note));
        });
    }

    [Fact]
    public async Task Every_unit_under_repair_has_one_open_repair_and_some_units_have_a_repair_in_the_past()
    {
        await SeedAsync();

        var repairs = await Api.QueryAsync(db => db.Set<Repair>().AsNoTracking().ToListAsync(Ct));
        var units = await Api.QueryAsync(db => db.Set<Asset>().AsNoTracking().ToListAsync(Ct));
        var open = repairs.Where(r => r.Status == RepairStatus.Open).Select(r => r.AssetId).Order().ToList();
        Assert.Equal(units.Where(a => a.Status == AssetStatus.UnderRepair).Select(a => a.Id).Order(), open);
        Assert.Equal(open.Count, open.Distinct().Count());
        var closed = repairs.Where(r => r.Status == RepairStatus.Closed).ToList();
        Assert.InRange(closed.Count, 10, 60);
        var now = Api.Time.GetUtcNow();
        Assert.All(closed, r =>
        {
            Assert.Equal((RepairOutcome.Repaired, true, true), (r.Outcome, r.ClosedAt > r.OpenedAt, r.ClosedAt < now));
            Assert.NotEqual(AssetStatus.Retired, units.Single(a => a.Id == r.AssetId).Status);
            Assert.True(r.Cost is null or > 0);
        });
        Assert.Contains(closed, r => r.Cost is not null);
    }

    [Fact]
    public async Task The_service_history_leaves_some_units_due_and_some_not_and_a_second_seed_adds_none()
    {
        await SeedAsync();

        var services = await Api.QueryAsync(db => db.Set<Booking>().AsNoTracking()
            .Where(b => b.Kind == BookingKind.Maintenance && b.Purpose == BookingPurpose.Service).ToListAsync(Ct));
        Assert.Equal(ExpectedServices, services.Count);
        var now = Api.Time.GetUtcNow();
        Assert.All(services, b => Assert.True(b.EndAt < now.AddDays(-RepairSeedData.NewestServiceDaysAgo + 1)));
        var auckland = await Api.QueryAsync(db => db.Set<Branch>().AsNoTracking().SingleAsync(b => b.Code == "AKL01", Ct));
        var asset = await Api.QueryAsync(db => db.Set<Asset>().AsNoTracking().Where(a => a.BranchId == auckland.Id).Select(a => a.Id).ToListAsync(Ct));
        Assert.Contains(services, b => asset.Contains(b.AssetId));

        var again = await SeedAsync();

        Assert.True(again.AddedNothing);
        Assert.Equal(ExpectedServices, await Api.QueryAsync(db => db.Set<Booking>().CountAsync(b => b.Purpose == BookingPurpose.Service, Ct)));
    }

    [Fact]
    public async Task Seeding_on_a_later_day_blocks_no_asset_a_second_time()
    {
        await SeedAsync();
        Api.Time.Advance(TimeSpan.FromDays(10));

        var again = await SeedAsync();

        Assert.True(again.AddedNothing, again.ToString());
    }

    [Fact]
    public async Task Seeding_again_changes_nothing()
    {
        await SeedAsync();
        var before = await SnapshotAsync();

        var again = await SeedAsync();

        Assert.True(again.AddedNothing, again.ToString());
        Assert.Equal(before, await SnapshotAsync());
    }

    [Fact]
    public async Task Seeding_leaves_what_already_exists_as_it_is()
    {
        var north = await Api.CreateRegionAsync("NTH", "Northland", Currency.NZD, 0.15m);
        var auckland = await Api.CreateBranchAsync(north, "AKL01", "Auckland Central");
        var earthmoving = await Api.CreateCategoryAsync("earthmoving", sortOrder: 0);
        var cleaning = await Api.CreateCategoryAsync("Cleaning", sortOrder: 1);
        var excavators = await Api.CreateCategoryAsync("Excavators", earthmoving);
        var ownMini = await Api.CreateProductAsync(excavators, "EXC-17", "Our own mini excavator");
        var ownAsset = await Api.CreateAssetAsync(ownMini, auckland, "EXC-0001");
        var seededFirst = CatalogueSeedData.Assets.Single(a => a.AssetTag == "EXC-0001");

        var result = await SeedAsync();

        Assert.Equal((3, 6), (result.Regions, result.Branches));
        Assert.Equal((10, 59, 599), (result.Categories, result.Products, result.Assets));
        Assert.Equal(ExpectedStatusChanges - (seededFirst.Status == AssetStatus.InService ? 0 : 1), result.StatusChanges);
        var topLevel = await Api.QueryAsync(db => db.Set<Category>().Where(c => c.ParentId == null)
            .OrderBy(c => c.SortOrder).Select(c => new { c.Id, c.Name }).ToListAsync(Ct));
        Assert.Equal(
            [(earthmoving.Id, "earthmoving"), (cleaning.Id, "Cleaning")],
            topLevel.Take(2).Select(c => (c.Id, c.Name)));
        Assert.Equal(["Access", "Power and air", "Site equipment"], topLevel.Skip(2).Select(c => c.Name));
        Assert.Equal(1, await Api.QueryAsync(db => db.Set<Category>().CountAsync(c => c.ParentId == earthmoving.Id && c.Name == "Excavators", Ct)));
        Assert.Equal("Our own mini excavator", await Api.QueryAsync(db => db.Set<Product>().Where(p => p.Id == ownMini.Id).Select(p => p.Name).SingleAsync(Ct)));
        Assert.Equal("SN-EXC-0001", await Api.QueryAsync(db => db.Set<Asset>().Where(a => a.Id == ownAsset.Id).Select(a => a.SerialNumber).SingleAsync(Ct)));
        Assert.Equal(0, await Api.QueryAsync(db => db.Set<AssetStatusChange>().CountAsync(c => c.AssetId == ownAsset.Id, Ct)));
        Assert.Equal("Northland", await Api.QueryAsync(db => db.Set<Region>().Where(r => r.Id == north.Id).Select(r => r.Name).SingleAsync(Ct)));
        Assert.Equal(0, await Api.QueryAsync(db => db.Set<BranchOpeningHours>().CountAsync(h => h.BranchId == auckland.Id, Ct)));
        Assert.Equal(0, await Api.QueryAsync(db => db.Set<BranchClosure>().CountAsync(c => c.BranchId == auckland.Id, Ct)));
        var staff = await Api.QueryAsync(db => db.Users.SingleAsync(u => u.Email == "akl.staff@example.test", Ct));
        Assert.Equal(auckland.Id, staff.HomeBranchId);
    }

    [Fact]
    public async Task Seeding_leaves_existing_customers_and_price_lists_as_they_are()
    {
        var north = await Api.CreateRegionAsync("NTH", "North");
        var ownList = await Api.CreatePriceListAsync("Our North list", north, new DateOnly(2026, 1, 1));
        var seededName = PricingSeedData.Customers[0].Name;
        var ownCustomer = await Api.CreateWalkInAsync(seededName.ToUpperInvariant(), "09 000 0001");

        var result = await SeedAsync();

        Assert.Equal((47, 3 + 2, 60 + 60 + 58 + 12 + 8), (result.Customers, result.PriceLists, result.PriceRates));
        var kept = await Api.QueryAsync(db => db.Set<Customer>().SingleAsync(c => c.Id == ownCustomer.Id, Ct));
        Assert.Equal("09 000 0001", kept.Phone);
        Assert.Equal(0, await Api.QueryAsync(db => db.Set<PriceRate>().CountAsync(r => r.PriceListId == ownList.Id, Ct)));
        Assert.Equal(1, await Api.QueryAsync(db => db.Set<PriceList>().CountAsync(l => l.RegionId == north.Id && l.ValidFrom == new DateOnly(2026, 1, 1), Ct)));
    }

    [Fact]
    public async Task Seeding_leaves_a_customers_own_list_from_the_same_date_and_adds_none_for_an_inactive_customer()
    {
        var totara = await Api.CreateAccountAsync("Totara Earthworks Ltd", "accounts@totara.example", 20);
        var ownList = await Api.CreateCustomerPriceListAsync("Totara's own", totara, new DateOnly(2026, 1, 1));
        await Api.CreateAccountAsync("Basalt Civil Ltd", "accounts@basalt.example", isActive: false);

        var result = await SeedAsync();

        Assert.Equal((46, 4, 60 + 60 + 60 + 58), (result.Customers, result.PriceLists, result.PriceRates));
        var ownLists = await Api.QueryAsync(db => db.Set<PriceList>().Where(l => l.CustomerId != null)
            .Select(l => new { l.Name, l.CustomerId }).ToListAsync(Ct));
        Assert.Equal([("Totara's own", (int?)totara.Id)], ownLists.Select(l => (l.Name, l.CustomerId)));
        Assert.Equal(0, await Api.QueryAsync(db => db.Set<PriceRate>().CountAsync(r => r.PriceListId == ownList.Id, Ct)));
    }

    [Theory]
    [InlineData("admin@example.test", UserRole.Admin, null, null)]
    [InlineData("north.manager@example.test", UserRole.RegionManager, "NTH", null)]
    [InlineData("aus.manager@example.test", UserRole.RegionManager, "AUS", null)]
    [InlineData("akl.staff@example.test", UserRole.Staff, null, "AKL01")]
    [InlineData("syd.staff@example.test", UserRole.Staff, null, "SYD01")]
    public async Task Seeded_users_sign_in_with_their_role_and_scope(string email, UserRole role, string? regionCode, string? branchCode)
    {
        await SeedAsync();
        var regionId = regionCode is null
            ? (int?)null
            : await Api.QueryAsync(db => db.Set<Region>().Where(r => r.Code == regionCode).Select(r => r.Id).SingleAsync(Ct));
        var branchId = branchCode is null
            ? (int?)null
            : await Api.QueryAsync(db => db.Set<Branch>().Where(b => b.Code == branchCode).Select(b => b.Id).SingleAsync(Ct));

        using var client = await SignedInClientAsync(email);
        var me = await client.GetFromJsonAsync<MeResponse>("/api/auth/me", Json, Ct);

        Assert.NotNull(me);
        Assert.Equal((role, regionId, branchId), (me.Role, me.RegionId, me.HomeBranchId));
    }

    [Fact]
    public async Task Seeds_a_staff_member_who_has_left_and_a_shift_lead_who_signs_in_with_a_code()
    {
        await SeedAsync();
        using var client = CreateClient();

        var former = await client.SendJsonAsync(
            HttpMethod.Post, "/api/auth/login", new { email = SeedData.FormerStaffEmail, password = TestUsers.Password });
        var password = await (await client.SendJsonAsync(
            HttpMethod.Post, "/api/auth/login", new { email = SeedData.ShiftLeadEmail, password = TestUsers.Password }))
            .ReadOkJsonAsync<LoginResponse>();
        var code = await client.SendJsonAsync(
            HttpMethod.Post, "/api/auth/login/two-factor", new { code = Totp.Code(SeedData.ShiftLeadAuthenticatorKey) });
        var lead = await code.ReadOkJsonAsync<MeResponse>();

        await AssertProblem(former, HttpStatusCode.Unauthorized, AuthEndpoints.InvalidCredentials);
        Assert.Equal(new LoginResponse(true, null), password);
        var auckland = await Api.QueryAsync(db => db.Set<Branch>().Where(b => b.Code == "AKL01").Select(b => b.Id).SingleAsync(Ct));
        Assert.Equal(("Kiri Auckland", UserRole.Staff, (int?)auckland), (lead.DisplayName, lead.Role, lead.HomeBranchId));
    }

    [Fact]
    public async Task Seeds_a_confirmed_storefront_login_for_the_discounted_account_customer_once()
    {
        await SeedAsync();
        var again = await SeedAsync();
        var seed = PricingSeedData.OnlineCustomer;
        using var shop = Api.CreateShopClient();

        var me = await (await shop.SendJsonAsync(
            HttpMethod.Post, "/api/shop/auth/login", new { email = seed.Email, password = TestUsers.Password }))
            .ReadOkJsonAsync<ShopMeResponse>();

        Assert.Equal(0, again.CustomerLogins);
        var customer = await Api.QueryAsync(db => db.Set<Customer>().SingleAsync(c => c.Name == seed.Name, Ct));
        Assert.Equal((seed.Email, true, seed.Name, (int?)customer.Id), (me.Email, me.EmailConfirmed, me.Name, me.CustomerId));
        Assert.True(customer.DiscountPercent > 0);
        Assert.Single(await Api.QueryAsync(db => db.Users.Where(u => u.Kind == UserKind.Customer).ToListAsync(Ct)));
    }

    [Fact]
    public async Task The_audit_log_starts_with_the_seeded_users()
    {
        await SeedAsync();
        var again = await SeedAsync();

        var entries = await Api.QueryAsync(db => db.Set<AuditEntry>()
            .Join(db.Users, e => e.SubjectUserId, u => u.Id, (e, u) => new { e.Kind, e.ActorUserId, u.Email, e.Details })
            .ToListAsync(Ct));
        var adminId = await Api.QueryAsync(db => db.Users.Where(u => u.Email == SeedData.AdminEmail).Select(u => u.Id).SingleAsync(Ct));
        var leadId = await Api.QueryAsync(db => db.Users.Where(u => u.Email == SeedData.ShiftLeadEmail).Select(u => u.Id).SingleAsync(Ct));

        Assert.Equal(0, again.Users);
        Assert.Equal(SeedData.Users.Count + 2, entries.Count);
        Assert.Equal(
            SeedData.Users.Select(u => u.Email).Order(),
            entries.Where(e => e.Kind == AuditKind.UserCreated && e.ActorUserId == adminId).Select(e => e.Email).Order());
        Assert.Contains(entries, e => (e.Kind, e.Email, e.Details) == (AuditKind.UserCreated, "north.manager@example.test", "Created Noa North (north.manager@example.test) as region manager at North."));
        Assert.Contains(entries, e => (e.Kind, e.Email, e.Details) == (AuditKind.UserCreated, "admin@example.test", "Created Avery Admin (admin@example.test) as admin."));
        Assert.Contains(entries, e => (e.Kind, e.ActorUserId, e.Email) == (AuditKind.UserDisabled, adminId, SeedData.FormerStaffEmail));
        Assert.Contains(entries, e => (e.Kind, e.ActorUserId, e.Email) == (AuditKind.TwoFactorEnabled, leadId, SeedData.ShiftLeadEmail));
    }

    [Fact]
    public async Task The_seed_command_runs_only_in_Development_and_Demo()
    {
        var output = new StringWriter();

        var exitCode = await SeedCommand.RunAsync(Api.Services, output, Ct);

        Assert.Equal(1, exitCode);
        Assert.Contains("only in the Development and Demo environments", output.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, await Api.QueryAsync(db => db.Set<Region>().CountAsync(Ct)));
    }

    [Fact]
    public async Task Seeding_again_with_other_IDs_adds_the_same_orders_and_transfers()
    {
        await SeedAsync();
        var first = await RentalsAsync();
        var firstAuckland = await AucklandIdAsync();
        await Api.ResetAsync();

        var result = await SeedAsync();

        // A reset deletes the rows but does not set the IDs back, so every branch has another ID now.
        Assert.NotEqual(firstAuckland, await AucklandIdAsync());
        Assert.Equal((7 * OrderSeedData.Orders.Count + 1, 3 * TransferSeedData.Transfers.Count), (result.Orders, result.Transfers));
        Assert.Equal(first, await RentalsAsync());
    }

    private Task<int> AucklandIdAsync() =>
        Api.QueryAsync(db => db.Set<Branch>().Where(b => b.Code == "AKL01").Select(b => b.Id).SingleAsync(Ct));

    /// <summary>Every seeded order and transfer, without their IDs or numbers, one line each, sorted.</summary>
    private Task<List<string>> RentalsAsync() =>
        Api.QueryAsync(async db =>
        {
            var tags = await db.Set<Asset>().ToDictionaryAsync(a => a.Id, a => a.AssetTag, Ct);
            var orders = await (
                from o in db.Set<Order>()
                join b in db.Set<Branch>() on o.BranchId equals b.Id
                join c in db.Set<Customer>() on o.CustomerId equals c.Id
                select new
                {
                    b.Code,
                    c.Name,
                    o.Status,
                    o.PickupAt,
                    o.ReturnAt,
                    o.Total,
                    Units = o.Lines.SelectMany(l => l.Assets).Select(u => u.AssetId).ToList(),
                }).ToListAsync(Ct);
            var transfers = await (
                from t in db.Set<Transfer>()
                join f in db.Set<Branch>() on t.FromBranchId equals f.Id
                join d in db.Set<Branch>() on t.ToBranchId equals d.Id
                select new { From = f.Code, To = d.Code, t.Status, t.DispatchAt, Units = t.Assets.Select(a => a.AssetId).ToList() })
                .ToListAsync(Ct);
            string Tags(IEnumerable<int> ids) => string.Join(",", ids.Select(id => tags[id]).Order(StringComparer.Ordinal));
            return (List<string>)
            [
                .. orders.Select(o => $"{o.Code} {o.Name} {o.Status} {o.PickupAt:o} {o.ReturnAt:o} {o.Total} {Tags(o.Units)}")
                    .Concat(transfers.Select(t => $"{t.From} {t.To} {t.Status} {t.DispatchAt:o} {Tags(t.Units)}"))
                    .Order(StringComparer.Ordinal),
            ];
        });

    private Task<List<(string List, string Sku, PriceRate Rate)>> RatesAsync() =>
        Api.QueryAsync(async db => (await (
                from r in db.Set<PriceRate>()
                join l in db.Set<PriceList>() on r.PriceListId equals l.Id
                join p in db.Set<Product>() on r.ProductId equals p.Id
                select new { l.Name, p.Sku, Rate = r })
            .ToListAsync(Ct))
            .Select(r => (r.Name, r.Sku, r.Rate))
            .ToList());

    private static ProductRateCard Card(PriceRate r) =>
        new(r.HalfDayRate, r.DayRate, r.WeekRate, r.MonthRate, r.MinimumCharge, r.WeekendRate, r.LongTermRate);

    private async Task<SeedResult> SeedAsync()
    {
        await using var scope = Api.Services.CreateAsyncScope();
        var seeder = ActivatorUtilities.CreateInstance<DevSeeder>(scope.ServiceProvider);
        return await seeder.SeedAsync(TestUsers.Password, Ct);
    }

    private Task<(int Regions, int Branches, int Hours, int Closures, int Users)> CountsAsync() =>
        Api.QueryAsync(async db => (
            await db.Set<Region>().CountAsync(Ct),
            await db.Set<Branch>().CountAsync(Ct),
            await db.Set<BranchOpeningHours>().CountAsync(Ct),
            await db.Set<BranchClosure>().CountAsync(Ct),
            await db.Users.CountAsync(u => u.Kind == UserKind.Staff, Ct)));

    /// <summary>Every row's identity and version, so any insert, update or delete shows.</summary>
    private Task<string> SnapshotAsync() =>
        Api.QueryAsync(async db =>
        {
            var regions = await db.Set<Region>().OrderBy(r => r.Id)
                .Select(r => $"{r.Id}:{r.Code}:{r.Name}:{r.TaxRate}:{r.UpdatedAt}").ToListAsync(Ct);
            var branches = await db.Set<Branch>().OrderBy(b => b.Id)
                .Select(b => new { b.Id, b.Code, b.RowVersion }).ToListAsync(Ct);
            var hours = await db.Set<BranchOpeningHours>().OrderBy(h => h.BranchId).ThenBy(h => h.DayOfWeek)
                .Select(h => $"{h.BranchId}:{h.DayOfWeek}:{h.OpensAt}-{h.ClosesAt}").ToListAsync(Ct);
            var closures = await db.Set<BranchClosure>().OrderBy(c => c.Id)
                .Select(c => $"{c.Id}:{c.BranchId}:{c.Date}").ToListAsync(Ct);
            var users = await db.Users.OrderBy(u => u.Id)
                .Select(u => $"{u.Id}:{u.Email}:{u.ConcurrencyStamp}").ToListAsync(Ct);
            var roles = await db.Set<IdentityUserRole<int>>().OrderBy(r => r.UserId)
                .Select(r => $"{r.UserId}:{r.RoleId}").ToListAsync(Ct);
            var categories = await db.Set<Category>().OrderBy(c => c.Id)
                .Select(c => $"{c.Id}:{c.ParentId}:{c.Name}:{c.SortOrder}:{c.UpdatedAt}").ToListAsync(Ct);
            var products = await db.Set<Product>().OrderBy(p => p.Id)
                .Select(p => new { p.Id, p.Sku, p.RowVersion }).ToListAsync(Ct);
            var assets = await db.Set<Asset>().OrderBy(a => a.Id)
                .Select(a => new { a.Id, a.AssetTag, a.RowVersion }).ToListAsync(Ct);
            var changes = await db.Set<AssetStatusChange>().OrderBy(c => c.Id)
                .Select(c => $"{c.Id}:{c.AssetId}:{c.ToStatus}:{c.At}").ToListAsync(Ct);
            var bookings = await db.Set<Booking>().OrderBy(b => b.Id)
                .Select(b => $"{b.Id}:{b.AssetId}:{b.Kind}:{b.Status}:{b.StartAt}:{b.EndAt}").ToListAsync(Ct);
            var customers = await db.Set<Customer>().OrderBy(c => c.Id)
                .Select(c => new { c.Id, c.Name, c.RowVersion }).ToListAsync(Ct);
            var lists = await db.Set<PriceList>().OrderBy(l => l.Id)
                .Select(l => new { l.Id, l.Name, l.RowVersion }).ToListAsync(Ct);
            var rates = await db.Set<PriceRate>().OrderBy(r => r.PriceListId).ThenBy(r => r.ProductId)
                .Select(r => $"{r.PriceListId}:{r.ProductId}:{r.DayRate}").ToListAsync(Ct);
            var orders = await db.Set<Order>().OrderBy(o => o.Id)
                .Select(o => new { o.Id, o.Number, o.Status, o.RowVersion }).ToListAsync(Ct);
            var events = await db.Set<OrderEvent>().OrderBy(e => e.Id).Select(e => $"{e.Id}:{e.OrderId}:{e.Type}").ToListAsync(Ct);
            return string.Join("\n",
                [
                    .. regions, .. branches.Select(b => $"{b.Id}:{b.Code}:{Convert.ToBase64String(b.RowVersion)}"), .. hours,
                    .. closures, .. users, .. roles, .. categories,
                    .. products.Select(p => $"{p.Id}:{p.Sku}:{Convert.ToBase64String(p.RowVersion)}"),
                    .. assets.Select(a => $"{a.Id}:{a.AssetTag}:{Convert.ToBase64String(a.RowVersion)}"), .. changes, .. bookings,
                    .. customers.Select(c => $"{c.Id}:{c.Name}:{Convert.ToBase64String(c.RowVersion)}"),
                    .. lists.Select(l => $"{l.Id}:{l.Name}:{Convert.ToBase64String(l.RowVersion)}"), .. rates,
                    .. orders.Select(o => $"{o.Id}:{o.Number}:{o.Status}:{Convert.ToBase64String(o.RowVersion)}"), .. events,
                ]);
        });
}
