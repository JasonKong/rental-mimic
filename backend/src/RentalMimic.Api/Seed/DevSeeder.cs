using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Infrastructure.Storage;
using RentalMimic.Api.Modules.Auth;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Billing;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Modules.Customers;
using RentalMimic.Api.Modules.Pricing;

namespace RentalMimic.Api.Seed;

/// <summary>What one run added. A run on a database that is already seeded adds nothing.</summary>
public sealed record SeedResult(
    int Regions,
    int Branches,
    int OpeningHours,
    int Closures,
    int Users,
    int Categories,
    int Products,
    int Assets,
    int StatusChanges,
    int MaintenanceBlocks,
    int Customers,
    int CustomerLogins,
    int PriceLists,
    int PriceRates,
    int Orders,
    int Transfers,
    int Images,
    int Repairs = 0,
    int Services = 0)
{
    public bool AddedNothing =>
        Regions + Branches + OpeningHours + Closures + Users + Categories + Products + Assets + StatusChanges
        + MaintenanceBlocks + Customers + CustomerLogins + PriceLists + PriceRates + Orders + Transfers + Images + Repairs + Services == 0;
}

/// <summary>
/// Adds the records of <see cref="SeedData"/>, <see cref="CatalogueSeedData"/>,
/// <see cref="AvailabilitySeedData"/>, <see cref="PricingSeedData"/> and <see cref="OrderSeedData"/> that
/// are missing, matched by region code, branch code, email, category name under its parent, SKU,
/// asset tag, customer name, a price list's region and start date, and a customer's own list's
/// customer and start date; a branch with no orders gets the seeded orders, and the seeded storefront
/// login gets one online order when its customer has none. What exists is left
/// as it is: a branch that is already there keeps its own details, hours and closures, a product
/// keeps its own details and assets, and a price list keeps its own rates. A maintenance block is added to an asset in
/// service that has never had one, when nothing else is booked then. Everything is written in one
/// transaction.
/// </summary>
public sealed class DevSeeder(
    AppDbContext db,
    UserManager<AppUser> users,
    IUserStore<AppUser> userStore,
    RoleManager<IdentityRole<int>> roles,
    IPricingService pricing,
    IAvailabilityService availability,
    IBranchCalendar calendar,
    IAssetMoves moves,
    IImageStore images,
    TimeProvider time)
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
        var branchSlugs = (await db.Branches().Select(b => b.Slug).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        var newBranches = SeedData.Branches
            .Where(b => !existingBranches.Contains(b.Code) && regionIds.ContainsKey(b.RegionCode))
            .Select(b => NewBranch(b, regionIds[b.RegionCode], ClaimSlug(branchSlugs, b.Name)))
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
        var addedUsers = await AddMissingUsersAsync(password, regionIds, branchIds, ct);
        var catalogue = await AddMissingCatalogueAsync(branchIds, ct);
        var pictures = await AddMissingPicturesAsync(ct);
        var maintenance = await AddMissingMaintenanceAsync(ct);
        var services = await AddMissingServiceHistoryAsync(ct);
        var customers = await AddMissingCustomersAsync(ct);
        var customerLogins = await AddMissingCustomerLoginAsync(password, ct);
        var (priceLists, priceRates) = await AddMissingPriceListsAsync(regionIds, ct);
        var (customerLists, customerRates) = await AddMissingCustomerPriceListsAsync(ct);
        var adminId = (await users.FindByEmailAsync(SeedData.AdminEmail)
            ?? throw new InvalidOperationException($"The seeded admin {SeedData.AdminEmail} is missing.")).Id;
        var orderSeeder = new OrderSeeder(db, pricing, availability, calendar, new InvoiceIssuer(db), new CreditNoteIssuer(db), new DebitNoteIssuer(db), time);
        var orders = await orderSeeder.AddMissingAsync(adminId, ct);
        orders += await orderSeeder.AddOnlineOrderAsync(ct);
        var transfers = await new TransferSeeder(db, availability, moves, calendar, time).AddMissingAsync(adminId, ct);
        // Last, so the booked repair takes a unit no order or transfer wants.
        var outsideRepairs = await new RepairSeeder(db, time).AddMissingAsync(adminId, ct);

        return new SeedResult(
            newRegions.Count,
            newBranches.Count,
            newBranches.Sum(b => b.OpeningHours.Count),
            closures.Count,
            addedUsers,
            catalogue.Categories,
            catalogue.Products,
            catalogue.Assets,
            catalogue.StatusChanges,
            maintenance,
            customers,
            customerLogins,
            priceLists + customerLists,
            priceRates + customerRates,
            orders,
            transfers,
            pictures,
            catalogue.Repairs + outsideRepairs,
            services);
    }

    /// <summary>
    /// A drawn picture for each seeded product that has none (M11). The files are written as the
    /// rows are added; if the transaction then fails, they stay behind unused, which is harmless.
    /// </summary>
    private async Task<int> AddMissingPicturesAsync(CancellationToken ct)
    {
        var parents = CatalogueSeedData.Categories
            .Where(c => c.ParentName is not null)
            .ToDictionary(c => c.Name, c => c.ParentName!, StringComparer.Ordinal);
        var seeded = CatalogueSeedData.Products.ToDictionary(p => p.Sku, StringComparer.OrdinalIgnoreCase);
        var bare = await db.Products().Where(p => !p.Images.Any()).Select(p => new { p.Id, p.Sku, p.Name }).ToListAsync(ct);
        var added = new List<ProductImage>();
        foreach (var product in bare.Where(p => seeded.ContainsKey(p.Sku)))
        {
            var bytes = SeedPictures.Draw(parents[seeded[product.Sku].CategoryName], product.Sku);
            var key = ImageKeys.For(bytes, ImageHeader.Png);
            await images.SaveAsync(key, bytes, ct);
            added.Add(new ProductImage
            {
                ProductId = product.Id,
                Key = key,
                ContentType = ImageHeader.Png,
                Width = SeedPictures.Width,
                Height = SeedPictures.Height,
                ByteSize = bytes.Length,
                AltText = $"A simple drawing standing in for a photo of the {product.Name.ToLowerInvariant()}.",
            });
        }

        db.AddRange(added);
        await db.SaveChangesAsync(ct);
        return added.Count;
    }

    private async Task<int> AddMissingCustomersAsync(CancellationToken ct)
    {
        var existing = (await db.Customers().Select(c => c.Name).ToListAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = PricingSeedData.Customers
            .Where(c => !existing.Contains(c.Name))
            .Select(c => new Customer
            {
                Name = c.Name,
                Type = c.Type,
                Email = c.Email,
                Phone = c.Phone,
                DiscountPercent = c.DiscountPercent,
                IsActive = c.IsActive,
            })
            .ToList();
        db.AddRange(added);
        await db.SaveChangesAsync(ct);
        return added.Count;
    }

    /// <summary>
    /// A confirmed storefront login (M12) for <see cref="PricingSeedData.OnlineCustomer"/>, with the
    /// customer's email and the seeded users' password, so the demo can sign in to the storefront.
    /// Added only when the customer exists and neither it nor its email has a login yet.
    /// </summary>
    private async Task<int> AddMissingCustomerLoginAsync(string password, CancellationToken ct)
    {
        var seed = PricingSeedData.OnlineCustomer;
        var email = seed.Email ?? throw new InvalidOperationException($"The seeded customer {seed.Name} has no email.");
        var customerId = await db.Customers().Where(c => c.Name == seed.Name).Select(c => (int?)c.Id).SingleOrDefaultAsync(ct);
        if (customerId is null
            || await users.FindByEmailAsync(email) is not null
            || await db.Users.AnyAsync(u => u.CustomerId == customerId, ct))
        {
            return 0;
        }

        var user = new AppUser
        {
            Kind = UserKind.Customer,
            UserName = email,
            Email = email,
            EmailConfirmed = true,
            DisplayName = seed.Name,
            CustomerId = customerId,
        };
        Check(await users.CreateAsync(user, password), email);
        return 1;
    }

    /// <summary>
    /// A list is added only when its region exists, in the list's currency, and has no list from
    /// the same date; rates only for products that exist.
    /// </summary>
    private async Task<(int Lists, int Rates)> AddMissingPriceListsAsync(Dictionary<string, int> regionIds, CancellationToken ct)
    {
        var existing = (await db.PriceLists().Where(l => l.CustomerId == null).Select(l => new { l.RegionId, l.ValidFrom }).ToListAsync(ct))
            .Select(l => (l.RegionId, l.ValidFrom))
            .ToHashSet();
        var productIds = await db.Products().ToDictionaryAsync(p => p.Sku, p => p.Id, StringComparer.OrdinalIgnoreCase, ct);
        var currencies = await db.Regions().ToDictionaryAsync(r => r.Id, r => r.Currency, ct);
        var lists = new List<PriceList>();
        foreach (var seed in PricingSeedData.PriceLists)
        {
            int? regionId = seed.RegionCode is null ? null : regionIds.GetValueOrDefault(seed.RegionCode);
            if (regionId == 0
                || (regionId is { } id && currencies[id] != seed.Currency)
                || existing.Contains((regionId, seed.ValidFrom)))
            {
                continue;
            }

            var list = new PriceList { Name = seed.Name, RegionId = regionId, Currency = seed.Currency, ValidFrom = seed.ValidFrom };
            list.Rates.AddRange(NewRates(seed.Rates, productIds));
            lists.Add(list);
        }

        db.AddRange(lists);
        await db.SaveChangesAsync(ct);
        return (lists.Count, lists.Sum(l => l.Rates.Count));
    }

    /// <summary>
    /// A customer's own list is added only when the customer exists as an active account customer
    /// and has no list from the same date; rates only for products that exist.
    /// </summary>
    private async Task<(int Lists, int Rates)> AddMissingCustomerPriceListsAsync(CancellationToken ct)
    {
        var names = PricingSeedData.CustomerLists.Select(l => l.CustomerName).ToList();
        var customers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var customer in await db.Customers()
            .Where(c => names.Contains(c.Name) && c.Type == CustomerType.Account && c.IsActive)
            .OrderBy(c => c.Id)
            .Select(c => new { c.Name, c.Id })
            .ToListAsync(ct))
        {
            customers.TryAdd(customer.Name, customer.Id);
        }

        var existing = (await db.PriceLists().Where(l => l.CustomerId != null).Select(l => new { l.CustomerId, l.ValidFrom }).ToListAsync(ct))
            .Select(l => (l.CustomerId!.Value, l.ValidFrom))
            .ToHashSet();
        var productIds = await db.Products().ToDictionaryAsync(p => p.Sku, p => p.Id, StringComparer.OrdinalIgnoreCase, ct);
        var lists = new List<PriceList>();
        foreach (var seed in PricingSeedData.CustomerLists)
        {
            if (!customers.TryGetValue(seed.CustomerName, out var customerId) || existing.Contains((customerId, seed.ValidFrom)))
            {
                continue;
            }

            var list = new PriceList { Name = seed.Name, CustomerId = customerId, Currency = seed.Currency, ValidFrom = seed.ValidFrom };
            list.Rates.AddRange(NewRates(seed.Rates, productIds));
            lists.Add(list);
        }

        db.AddRange(lists);
        await db.SaveChangesAsync(ct);
        return (lists.Count, lists.Sum(l => l.Rates.Count));
    }

    private static IEnumerable<PriceRate> NewRates(IEnumerable<PricingSeedData.RateSeed> rates, Dictionary<string, int> productIds) =>
        rates
            .Where(r => productIds.ContainsKey(r.Sku))
            .Select(r => new PriceRate
            {
                ProductId = productIds[r.Sku],
                HalfDayRate = r.Rates.HalfDayRate,
                DayRate = r.Rates.DayRate,
                WeekRate = r.Rates.WeekRate,
                MonthRate = r.Rates.MonthRate,
                MinimumCharge = r.Rates.MinimumCharge,
                WeekendRate = r.Rates.WeekendRate,
                LongTermRate = r.Rates.LongTermRate,
            });

    private async Task<int> AddMissingMaintenanceAsync(CancellationToken ct)
    {
        var tags = AvailabilitySeedData.Maintenance.Select(m => m.AssetTag).ToList();
        var assets = await (
            from a in db.Assets()
            join b in db.Branches() on a.BranchId equals b.Id
            where tags.Contains(a.AssetTag) && a.Status == AssetStatus.InService
            select new { a.Id, a.AssetTag, b.TimeZoneId }).ToDictionaryAsync(a => a.AssetTag, StringComparer.OrdinalIgnoreCase, ct);
        var ids = assets.Values.Select(a => a.Id).ToList();
        var blockedBefore = (await db.Bookings()
            .Where(b => ids.Contains(b.AssetId) && b.Kind == BookingKind.Maintenance)
            .Select(b => b.AssetId)
            .Distinct()
            .ToListAsync(ct)).ToHashSet();

        var now = time.GetUtcNow();
        var added = 0;
        foreach (var seed in AvailabilitySeedData.Maintenance)
        {
            if (!assets.TryGetValue(seed.AssetTag, out var asset) || blockedBefore.Contains(asset.Id))
            {
                continue;
            }

            var today = DateOnly.FromDateTime(BranchTime.AtBranch(now, asset.TimeZoneId).DateTime);
            var firstDay = today.AddDays(seed.DaysAhead);
            var startAt = BranchTime.ToInstant(firstDay.ToDateTime(AvailabilitySeedData.StartsAt), asset.TimeZoneId)!.Value;
            var endAt = BranchTime.ToInstant(
                firstDay.AddDays(seed.Days - 1).ToDateTime(AvailabilitySeedData.EndsAt), asset.TimeZoneId)!.Value;
            if (await db.Bookings().Live(now).Overlapping(startAt, endAt).AnyAsync(b => b.AssetId == asset.Id, ct))
            {
                continue;
            }

            db.Add(new Booking
            {
                GroupId = Guid.CreateVersion7(now),
                AssetId = asset.Id,
                Kind = BookingKind.Maintenance,
                StartAt = startAt,
                EndAt = endAt,
                BlockedUntil = endAt,
                Status = BookingStatus.Active,
                Note = seed.Note,
            });
            added++;
        }

        await db.SaveChangesAsync(ct);
        return added;
    }

    /// <summary>
    /// A finished service (8 am to 5 pm, at the branch) for most units of a product with a service
    /// schedule that has none yet, so the Service due tab shows units that are due and units that
    /// are not (M20). A period another booking of the unit overlaps is left out.
    /// </summary>
    private async Task<int> AddMissingServiceHistoryAsync(CancellationToken ct)
    {
        var units = await (
            from a in db.Assets()
            join p in db.Products() on a.ProductId equals p.Id
            join b in db.Branches() on a.BranchId equals b.Id
            where a.Status != AssetStatus.Retired && p.ServiceIntervalDays != null
            select new { a.Id, a.AssetTag, Interval = p.ServiceIntervalDays!.Value, b.TimeZoneId }).ToListAsync(ct);
        var ids = units.Select(u => u.Id).ToList();
        var serviced = (await db.Bookings()
            .Where(b => ids.Contains(b.AssetId) && b.Kind == BookingKind.Maintenance && b.Purpose == BookingPurpose.Service)
            .Select(b => b.AssetId)
            .Distinct()
            .ToListAsync(ct)).ToHashSet();

        var now = time.GetUtcNow();
        var added = 0;
        foreach (var unit in units.Where(u => !serviced.Contains(u.Id)))
        {
            if (RepairSeedData.DaysSinceServiceOf(unit.AssetTag, unit.Interval) is not { } daysAgo)
            {
                continue;
            }

            var day = DateOnly.FromDateTime(BranchTime.AtBranch(now, unit.TimeZoneId).DateTime).AddDays(-daysAgo);
            var startAt = BranchTime.ToInstant(day.ToDateTime(AvailabilitySeedData.StartsAt), unit.TimeZoneId)!.Value;
            var endAt = BranchTime.ToInstant(day.ToDateTime(AvailabilitySeedData.EndsAt), unit.TimeZoneId)!.Value;
            if (await db.Bookings().Live(now).Overlapping(startAt, endAt).AnyAsync(b => b.AssetId == unit.Id, ct))
            {
                continue;
            }

            db.Add(new Booking
            {
                GroupId = Guid.CreateVersion7(now),
                AssetId = unit.Id,
                Kind = BookingKind.Maintenance,
                Purpose = BookingPurpose.Service,
                StartAt = startAt,
                EndAt = endAt,
                BlockedUntil = endAt,
                Status = BookingStatus.Active,
                Note = "Scheduled service",
            });
            added++;
        }

        await db.SaveChangesAsync(ct);
        return added;
    }

    private async Task<(int Categories, int Products, int Assets, int StatusChanges, int Repairs)> AddMissingCatalogueAsync(
        Dictionary<string, int> branchIds, CancellationToken ct)
    {
        var existing = await db.Categories().Select(c => new { c.Id, c.ParentId, c.Name, c.Slug, c.SortOrder }).ToListAsync(ct);
        var categorySlugs = existing.Select(c => c.Slug).ToHashSet(StringComparer.Ordinal);
        var categoryIds = existing.ToDictionary(c => (c.ParentId, c.Name), c => c.Id, NameUnderParent.Comparer);
        var nextSortOrder = existing.GroupBy(c => c.ParentId ?? 0).ToDictionary(g => g.Key, g => g.Max(c => c.SortOrder) + 1);
        var addedCategories = 0;
        foreach (var seed in CatalogueSeedData.Categories)
        {
            // Top-level categories come first, so a subcategory's parent is always there.
            int? parentId = seed.ParentName is null ? null : categoryIds[(null, seed.ParentName)];
            if (categoryIds.ContainsKey((parentId, seed.Name)))
            {
                continue;
            }

            var sortOrder = nextSortOrder.GetValueOrDefault(parentId ?? 0);
            nextSortOrder[parentId ?? 0] = sortOrder + 1;
            var category = new Category
            {
                ParentId = parentId,
                Name = seed.Name,
                Slug = ClaimSlug(categorySlugs, seed.Name),
                SortOrder = sortOrder,
            };
            db.Add(category);
            await db.SaveChangesAsync(ct);
            categoryIds[(parentId, seed.Name)] = category.Id;
            addedCategories++;
        }

        var subcategoryIds = CatalogueSeedData.Categories
            .Where(c => c.ParentName is not null)
            .ToDictionary(c => c.Name, c => categoryIds[(categoryIds[(null, c.ParentName!)], c.Name)], StringComparer.Ordinal);
        var existingSkus = (await db.Products().Select(p => p.Sku).ToListAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var productSlugs = (await db.Products().Select(p => p.Slug).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        var newProducts = CatalogueSeedData.Products
            .Where(p => !existingSkus.Contains(p.Sku))
            .Select(p => new Product
            {
                CategoryId = subcategoryIds[p.CategoryName],
                Sku = p.Sku,
                Name = p.Name,
                Slug = ClaimSlug(productSlugs, p.Name),
                Description = p.Description,
                Specs = [.. p.Specs],
                TurnaroundMinutes = p.TurnaroundMinutes,
                ServiceIntervalDays = p.ServiceIntervalDays,
                IsActive = p.IsActive,
            })
            .ToList();
        db.AddRange(newProducts);
        await db.SaveChangesAsync(ct);

        var productIds = await db.Products().ToDictionaryAsync(p => p.Sku, p => p.Id, StringComparer.OrdinalIgnoreCase, ct);
        var existingTags = (await db.Assets().Select(a => a.AssetTag).ToListAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var newAssets = CatalogueSeedData.Assets
            .Where(a => !existingTags.Contains(a.AssetTag) && branchIds.ContainsKey(a.BranchCode))
            .Select(a => (Seed: a, Asset: new Asset
            {
                ProductId = productIds[a.Sku],
                BranchId = branchIds[a.BranchCode],
                AssetTag = a.AssetTag,
                SerialNumber = a.SerialNumber,
                Status = a.Status,
                AcquiredOn = a.AcquiredOn,
            }))
            .ToList();
        db.AddRange(newAssets.Select(a => a.Asset));
        await db.SaveChangesAsync(ct);

        var adminId = (await users.FindByEmailAsync(SeedData.AdminEmail)
            ?? throw new InvalidOperationException($"The seeded admin {SeedData.AdminEmail} is missing.")).Id;
        var now = time.GetUtcNow();
        var statusChanges = newAssets
            .Where(a => a.Seed.Status != AssetStatus.InService)
            .Select(a => new AssetStatusChange
            {
                AssetId = a.Asset.Id,
                FromStatus = AssetStatus.InService,
                ToStatus = a.Seed.Status,
                Reason = a.Seed.Reason!,
                At = now.AddHours(-a.Seed.HoursAgo),
                By = adminId,
            })
            .ToList();
        db.AddRange(statusChanges);

        // A unit under repair has its repair open (M20).
        var repairs = newAssets
            .Where(a => a.Seed.Status == AssetStatus.UnderRepair)
            .Select(a => new Repair
            {
                AssetId = a.Asset.Id,
                Description = a.Seed.Reason!,
                OpenedAt = now.AddHours(-a.Seed.HoursAgo),
                OpenedBy = adminId,
                Status = RepairStatus.Open,
            })
            .ToList();

        // Some units in service were repaired in the past: a closed repair with its cost, and the two status changes that went with it.
        foreach (var (seed, asset) in newAssets.Where(a => a.Seed.Status == AssetStatus.InService))
        {
            if (RepairSeedData.ClosedRepairOf(seed.AssetTag) is not { } past)
            {
                continue;
            }

            var opened = now.AddDays(-past.OpenedDaysAgo);
            var closed = opened.AddDays(past.DaysOut);
            repairs.Add(new Repair
            {
                AssetId = asset.Id,
                Description = past.Description,
                OpenedAt = opened,
                OpenedBy = adminId,
                Status = RepairStatus.Closed,
                Outcome = RepairOutcome.Repaired,
                Cost = past.Cost,
                ClosedAt = closed,
                ClosedBy = adminId,
                ClosingNote = past.ClosingNote,
            });
            db.AddRange(
                new AssetStatusChange { AssetId = asset.Id, FromStatus = AssetStatus.InService, ToStatus = AssetStatus.UnderRepair, Reason = past.Description, At = opened, By = adminId },
                new AssetStatusChange { AssetId = asset.Id, FromStatus = AssetStatus.UnderRepair, ToStatus = AssetStatus.InService, Reason = past.ClosingNote ?? "Repaired", At = closed, By = adminId });
        }

        db.AddRange(repairs);
        await db.SaveChangesAsync(ct);

        return (addedCategories, newProducts.Count, newAssets.Count, statusChanges.Count, repairs.Count);
    }

    /// <summary>Category names compare as the database does: without regard to case.</summary>
    private static class NameUnderParent
    {
        public static readonly IEqualityComparer<(int? ParentId, string Name)> Comparer =
            EqualityComparer<(int? ParentId, string Name)>.Create(
                (a, b) => a.ParentId == b.ParentId && string.Equals(a.Name, b.Name, StringComparison.OrdinalIgnoreCase),
                key => HashCode.Combine(key.ParentId, StringComparer.OrdinalIgnoreCase.GetHashCode(key.Name)));
    }

    /// <summary>A free slug made from the name, marked as taken.</summary>
    private static string ClaimSlug(HashSet<string> taken, string name)
    {
        var slug = Slugs.FirstFree(taken, Slugs.From(name));
        taken.Add(slug);
        return slug;
    }

    private static Branch NewBranch(SeedData.BranchSeed seed, int regionId, string slug)
    {
        var branch = new Branch
        {
            Code = seed.Code,
            Name = seed.Name,
            Slug = slug,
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

    /// <summary>
    /// Adds the missing users: a user who has left is disabled, and the shift lead gets two-factor
    /// sign-in with a fixed key. The audit log records each one the admin created, and what was
    /// done to them since.
    /// </summary>
    private async Task<int> AddMissingUsersAsync(
        string password, Dictionary<string, int> regionIds, Dictionary<string, int> branchIds, CancellationToken ct)
    {
        foreach (var role in Enum.GetNames<UserRole>())
        {
            if (!await roles.RoleExistsAsync(role))
            {
                Check(await roles.CreateAsync(new IdentityRole<int>(role)), $"role {role}");
            }
        }

        var added = new List<(AppUser User, SeedData.UserSeed Seed)>();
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
                IsActive = seed.IsActive,
            };
            Check(await users.CreateAsync(user, password), seed.Email);
            Check(await users.AddToRoleAsync(user, seed.Role.ToString()), seed.Email);
            if (seed.AuthenticatorKey is { } key)
            {
                // Identity offers only a random key; the store sets this one, and enabling saves it.
                await ((IUserAuthenticatorKeyStore<AppUser>)userStore).SetAuthenticatorKeyAsync(user, key, ct);
                Check(await users.SetTwoFactorEnabledAsync(user, true), seed.Email);
            }

            added.Add((user, seed));
        }

        await RecordUsersAsync(added, ct);
        return added.Count;
    }

    private async Task RecordUsersAsync(List<(AppUser User, SeedData.UserSeed Seed)> added, CancellationToken ct)
    {
        if (added.Count == 0)
        {
            return;
        }

        var adminId = (await users.FindByEmailAsync(SeedData.AdminEmail)
            ?? throw new InvalidOperationException($"The seeded admin {SeedData.AdminEmail} is missing.")).Id;
        var regionNames = SeedData.Regions.ToDictionary(r => r.Code, r => r.Name);
        var now = time.GetUtcNow();
        foreach (var (user, seed) in added)
        {
            var place = seed.BranchCode ?? (seed.RegionCode is null ? null : regionNames[seed.RegionCode]);
            Record(AuditKind.UserCreated, adminId, UserEndpoints.DescribeCreated(seed.DisplayName, seed.Email, seed.Role, place));
            if (seed.AuthenticatorKey is not null)
            {
                Record(AuditKind.TwoFactorEnabled, user.Id, TwoFactorEndpoints.TurnedOn);
            }

            if (!seed.IsActive)
            {
                Record(AuditKind.UserDisabled, adminId, UserEndpoints.DescribeDisabled(seed.DisplayName));
            }

            void Record(AuditKind kind, int actorId, string details) => db.AuditEntries().Add(new AuditEntry
            {
                At = now,
                Kind = kind,
                ActorUserId = actorId,
                SubjectUserId = user.Id,
                Details = details,
            });
        }

        await db.SaveChangesAsync(ct);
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
