using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Modules.Auth;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Seed;
using RentalMimic.IntegrationTests.Infrastructure;

namespace RentalMimic.IntegrationTests.Seed;

public sealed class SeedTests(ApiFactory api) : ApiTest(api)
{
    /// <summary>Two holidays for every branch, plus one closure for one branch in each region.</summary>
    private const int ExpectedClosures = 7 * 2 + 4;

    private static readonly int ExpectedStatusChanges = CatalogueSeedData.Assets.Count(a => a.Status != AssetStatus.InService);

    [Fact]
    public async Task Seeding_an_empty_database_adds_the_made_up_company()
    {
        var result = await SeedAsync();

        Assert.Equal(
            new SeedResult(
                Regions: 4, Branches: 7, OpeningHours: 7 * 6, Closures: ExpectedClosures, Users: 12,
                Categories: 12, Products: 60, Assets: 600, StatusChanges: ExpectedStatusChanges,
                MaintenanceBlocks: AvailabilitySeedData.Maintenance.Count),
            result);
        var counts = await CountsAsync();
        Assert.Equal((4, 7, 42, ExpectedClosures, 12), (counts.Regions, counts.Branches, counts.Hours, counts.Closures, counts.Users));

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

        var statuses = await Api.QueryAsync(db => db.Set<Asset>().GroupBy(a => a.Status)
            .Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, Ct));
        Assert.Equal(
            CatalogueSeedData.Assets.CountBy(a => a.Status).OrderBy(kv => kv.Key),
            statuses.OrderBy(kv => kv.Key));
    }

    [Fact]
    public async Task Every_asset_out_of_service_has_its_status_change_by_the_admin()
    {
        await SeedAsync();

        var adminId = await Api.QueryAsync(db => db.Users.Where(u => u.Email == SeedData.AdminEmail).Select(u => u.Id).SingleAsync(Ct));
        var changes = await Api.QueryAsync(db => db.Set<AssetStatusChange>()
            .Join(db.Set<Asset>(), c => c.AssetId, a => a.Id, (c, a) => new { c, a.Status })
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
    public async Task The_seed_command_runs_only_in_Development()
    {
        var output = new StringWriter();

        var exitCode = await SeedCommand.RunAsync(Api.Services, output, Ct);

        Assert.Equal(1, exitCode);
        Assert.Contains("only in the Development environment", output.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, await Api.QueryAsync(db => db.Set<Region>().CountAsync(Ct)));
    }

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
            await db.Users.CountAsync(Ct)));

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
            return string.Join("\n",
                [
                    .. regions, .. branches.Select(b => $"{b.Id}:{b.Code}:{Convert.ToBase64String(b.RowVersion)}"), .. hours,
                    .. closures, .. users, .. roles, .. categories,
                    .. products.Select(p => $"{p.Id}:{p.Sku}:{Convert.ToBase64String(p.RowVersion)}"),
                    .. assets.Select(a => $"{a.Id}:{a.AssetTag}:{Convert.ToBase64String(a.RowVersion)}"), .. changes, .. bookings,
                ]);
        });
}
