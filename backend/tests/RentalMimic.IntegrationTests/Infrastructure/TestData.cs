using Microsoft.Extensions.DependencyInjection;
using RentalMimic.Api.Infrastructure;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Modules.Branches;

namespace RentalMimic.IntegrationTests.Infrastructure;

/// <summary>
/// Two regions, three branches and a user for each kind of role. North has Auckland and Hamilton;
/// Australia has Sydney. The north manager and the Auckland staff member are "in scope" for
/// Auckland; the Australia manager is the region manager from elsewhere.
/// </summary>
public sealed record World(
    Region North,
    Region Australia,
    Branch Auckland,
    Branch Hamilton,
    Branch Sydney,
    AppUser Admin,
    AppUser NorthManager,
    AppUser AustraliaManager,
    AppUser AucklandStaff);

/// <summary>Writes test rows straight to the database, the way a seed would.</summary>
public static class TestData
{
    public const string AdminEmail = "admin@example.test";
    public const string NorthManagerEmail = "north.manager@example.test";
    public const string AustraliaManagerEmail = "aus.manager@example.test";
    public const string AucklandStaffEmail = "akl.staff@example.test";

    public static async Task<World> CreateWorldAsync(this ApiFactory api)
    {
        var north = await api.CreateRegionAsync("NTH", "North");
        var australia = await api.CreateRegionAsync("AUS", "Australia", Currency.AUD, 0.10m);
        var auckland = await api.CreateBranchAsync(north, "AKL01", "Auckland");
        var hamilton = await api.CreateBranchAsync(north, "HAM01", "Hamilton");
        var sydney = await api.CreateBranchAsync(australia, "SYD01", "Sydney", "Australia/Sydney");
        return new World(
            north,
            australia,
            auckland,
            hamilton,
            sydney,
            await api.CreateUserAsync(AdminEmail, UserRole.Admin),
            await api.CreateUserAsync(NorthManagerEmail, UserRole.RegionManager, regionId: north.Id),
            await api.CreateUserAsync(AustraliaManagerEmail, UserRole.RegionManager, regionId: australia.Id),
            await api.CreateUserAsync(AucklandStaffEmail, UserRole.Staff, homeBranchId: auckland.Id));
    }

    public static async Task<Region> CreateRegionAsync(
        this ApiFactory api, string code, string name, Currency currency = Currency.NZD, decimal taxRate = 0.15m)
    {
        var region = new Region { Code = code, Name = name, Currency = currency, TaxRate = taxRate };
        await api.SaveAsync(region);
        return region;
    }

    public static async Task<Branch> CreateBranchAsync(
        this ApiFactory api, Region region, string code, string name, string timeZoneId = "Pacific/Auckland", bool isActive = true)
    {
        var branch = new Branch
        {
            RegionId = region.Id,
            Code = code,
            Name = name,
            Slug = await api.FreeSlugAsync(db => db.Set<Branch>().Select(b => b.Slug), name),
            TimeZoneId = timeZoneId,
            AddressLine = "1 Test Street",
            City = name,
            Postcode = "1010",
            Phone = "09 000 0000",
            IsActive = isActive,
        };
        await api.SaveAsync(branch);
        return branch;
    }

    public static async Task SaveAsync(this ApiFactory api, params object[] entities)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.AddRange(entities);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>A slug made from <paramref name="name"/> that no row in <paramref name="slugs"/> has yet, as the API would make it.</summary>
    public static Task<string> FreeSlugAsync(this ApiFactory api, Func<AppDbContext, IQueryable<string>> slugs, string name) =>
        api.QueryAsync(db => Slugs.FirstFreeAsync(slugs(db), Slugs.From(name), TestContext.Current.CancellationToken));

    /// <summary>Runs a query against the database, for checking what an endpoint stored.</summary>
    public static async Task<T> QueryAsync<T>(this ApiFactory api, Func<AppDbContext, Task<T>> query)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }
}
