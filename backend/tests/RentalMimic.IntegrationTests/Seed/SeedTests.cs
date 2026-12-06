using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Modules.Auth;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Seed;
using RentalMimic.IntegrationTests.Infrastructure;

namespace RentalMimic.IntegrationTests.Seed;

public sealed class SeedTests(ApiFactory api) : ApiTest(api)
{
    /// <summary>Two holidays for every branch, plus one closure for one branch in each region.</summary>
    private const int ExpectedClosures = 7 * 2 + 4;

    [Fact]
    public async Task Seeding_an_empty_database_adds_the_made_up_company()
    {
        var result = await SeedAsync();

        Assert.Equal(new SeedResult(Regions: 4, Branches: 7, OpeningHours: 7 * 6, Closures: ExpectedClosures, Users: 12), result);
        var counts = await CountsAsync();
        Assert.Equal((4, 7, 42, ExpectedClosures, 12), (counts.Regions, counts.Branches, counts.Hours, counts.Closures, counts.Users));

        var sydney = await Api.QueryAsync(db => db.Set<Branch>().Include(b => b.Region).Include(b => b.OpeningHours)
            .SingleAsync(b => b.Code == "SYD01", Ct));
        Assert.Equal(("Australia/Sydney", Currency.AUD, 0.10m), (sydney.TimeZoneId, sydney.Region.Currency, sydney.Region.TaxRate));
        Assert.DoesNotContain(sydney.OpeningHours, h => h.DayOfWeek == DayOfWeek.Sunday);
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

        var result = await SeedAsync();

        Assert.Equal((3, 6), (result.Regions, result.Branches));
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
            return string.Join("\n",
                [.. regions, .. branches.Select(b => $"{b.Id}:{b.Code}:{Convert.ToBase64String(b.RowVersion)}"), .. hours, .. closures, .. users, .. roles]);
        });
}
