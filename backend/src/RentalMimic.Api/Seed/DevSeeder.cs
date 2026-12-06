using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Modules.Branches;

namespace RentalMimic.Api.Seed;

/// <summary>What one run added. A run on a database that is already seeded adds nothing.</summary>
public sealed record SeedResult(int Regions, int Branches, int OpeningHours, int Closures, int Users)
{
    public bool AddedNothing => Regions + Branches + OpeningHours + Closures + Users == 0;
}

/// <summary>
/// Adds the records of <see cref="SeedData"/> that are missing, matched by region code, branch
/// code and email. What exists is left as it is: a branch that is already there keeps its own
/// details, hours and closures. Everything is written in one transaction.
/// </summary>
public sealed class DevSeeder(
    AppDbContext db,
    UserManager<AppUser> users,
    RoleManager<IdentityRole<int>> roles)
{
    public Task<SeedResult> SeedAsync(string password, CancellationToken ct = default) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            // A retry starts again from the database, not from what the failed attempt tracked.
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var result = await AddMissingAsync(password, ct);
            await transaction.CommitAsync(ct);
            return result;
        });

    private async Task<SeedResult> AddMissingAsync(string password, CancellationToken ct)
    {
        var existingRegions = await db.Regions().Select(r => r.Code).ToListAsync(ct);
        var newRegions = SeedData.Regions
            .Where(r => !existingRegions.Contains(r.Code))
            .Select(r => new Region { Code = r.Code, Name = r.Name, Currency = r.Currency, TaxRate = r.TaxRate })
            .ToList();
        db.AddRange(newRegions);
        await db.SaveChangesAsync(ct);
        var regionIds = await db.Regions().ToDictionaryAsync(r => r.Code, r => r.Id, ct);

        var existingBranches = await db.Branches().Select(b => b.Code).ToListAsync(ct);
        var newBranches = SeedData.Branches
            .Where(b => !existingBranches.Contains(b.Code) && regionIds.ContainsKey(b.RegionCode))
            .Select(b => NewBranch(b, regionIds[b.RegionCode]))
            .ToList();
        db.AddRange(newBranches);
        await db.SaveChangesAsync(ct);

        var closures = SeedData.Closures
            .SelectMany(closure => newBranches
                .Where(branch => closure.BranchCode is null
                    ? branch.RegionId == regionIds[closure.RegionCode]
                    : branch.Code == closure.BranchCode)
                .Select(branch => new BranchClosure { BranchId = branch.Id, Date = closure.Date, Reason = closure.Reason }))
            .ToList();
        db.AddRange(closures);
        await db.SaveChangesAsync(ct);

        var branchIds = await db.Branches().ToDictionaryAsync(b => b.Code, b => b.Id, ct);
        var addedUsers = await AddMissingUsersAsync(password, regionIds, branchIds);

        return new SeedResult(
            newRegions.Count,
            newBranches.Count,
            newBranches.Sum(b => b.OpeningHours.Count),
            closures.Count,
            addedUsers);
    }

    private static Branch NewBranch(SeedData.BranchSeed seed, int regionId)
    {
        var branch = new Branch
        {
            Code = seed.Code,
            Name = seed.Name,
            RegionId = regionId,
            TimeZoneId = seed.TimeZoneId,
            AddressLine = seed.AddressLine,
            City = seed.City,
            Postcode = seed.Postcode,
            Phone = seed.Phone,
        };

        foreach (var day in new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday })
        {
            branch.OpeningHours.Add(new BranchOpeningHours { DayOfWeek = day, OpensAt = seed.WeekdaysOpen, ClosesAt = seed.WeekdaysClose });
        }

        branch.OpeningHours.Add(new BranchOpeningHours
        {
            DayOfWeek = DayOfWeek.Saturday,
            OpensAt = SeedData.Saturday.Opens,
            ClosesAt = SeedData.Saturday.Closes,
        });
        return branch;
    }

    private async Task<int> AddMissingUsersAsync(
        string password, Dictionary<string, int> regionIds, Dictionary<string, int> branchIds)
    {
        foreach (var role in Enum.GetNames<UserRole>())
        {
            if (!await roles.RoleExistsAsync(role))
            {
                Check(await roles.CreateAsync(new IdentityRole<int>(role)), $"role {role}");
            }
        }

        var added = 0;
        foreach (var seed in SeedData.Users)
        {
            if (await users.FindByEmailAsync(seed.Email) is not null)
            {
                continue;
            }

            var user = new AppUser
            {
                UserName = seed.Email,
                Email = seed.Email,
                EmailConfirmed = true,
                DisplayName = seed.DisplayName,
                RegionId = seed.RegionCode is null ? null : regionIds[seed.RegionCode],
                HomeBranchId = seed.BranchCode is null ? null : branchIds[seed.BranchCode],
            };
            Check(await users.CreateAsync(user, password), seed.Email);
            Check(await users.AddToRoleAsync(user, seed.Role.ToString()), seed.Email);
            added++;
        }

        return added;
    }

    private static void Check(IdentityResult result, string what)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException(
                $"Seeding {what} failed: {string.Join(" ", result.Errors.Select(e => e.Description))}");
        }
    }
}
