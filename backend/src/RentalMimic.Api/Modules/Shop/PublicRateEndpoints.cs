using System.ComponentModel;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Modules.Pricing;

namespace RentalMimic.Api.Modules.Shop;

/// <summary>The lowest list day rate of a product in one currency, before tax, and the branch that has it.</summary>
public sealed record PublicFromRate(Money DayRate, PublicRateBranch Branch);

public sealed record PublicRateBranch(string Slug, string Name);

/// <summary>A product's "from" prices: one for each currency its list prices use, none when no list has a rate.</summary>
public sealed record PublicProductRates(string Product, List<PublicFromRate> Rates);

/// <summary>"From" prices for the catalogue (M18): what a day costs at the cheapest branch, for anyone.</summary>
public static class PublicRateEndpoints
{
    public const int MaxProducts = 50;

    public static RouteGroupBuilder MapPublicRates(this RouteGroupBuilder publicApi)
    {
        publicApi.MapGet("/rates", GetAsync).WithName("GetPublicRates");
        return publicApi;
    }

    public static RouteGroupBuilder MapShopRates(this RouteGroupBuilder shop)
    {
        shop.MapGet("/rates", GetOwnAsync)
            .WithName("GetShopRates")
            .RequireAuthorization(ShopSession.Policy)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        return shop;
    }

    /// <summary>
    /// For each product asked for, the lowest day rate per currency over the active branches, from
    /// the list prices a quote would use today and never a customer's. Products that are unknown or
    /// inactive are left out. Never cached, since price lists change.
    /// </summary>
    private static async Task<Results<Ok<List<PublicProductRates>>, ValidationProblem>> GetAsync(
        [Description("Product slugs, repeated: up to 50.")] string[]? product,
        HttpResponse response,
        AppDbContext db,
        IPricingService pricing,
        TimeProvider time,
        CancellationToken ct)
    {
        response.Headers.CacheControl = "no-store";
        return await AnswerAsync(product, db, pricing, time, null, ct);
    }

    /// <summary>
    /// A signed-in customer's own "from" prices (M22), for the currencies their own price list is
    /// in; no rates for a customer without one. Never cached.
    /// </summary>
    private static async Task<Results<Ok<List<PublicProductRates>>, ProblemHttpResult, ValidationProblem>> GetOwnAsync(
        [Description("Product slugs, repeated: up to 50.")] string[]? product,
        HttpContext http,
        ShopCarts carts,
        AppDbContext db,
        IPricingService pricing,
        TimeProvider time,
        CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        var (booker, problem) = await carts.BookerAsync(http.User, ct);
        if (booker is null)
        {
            return problem!;
        }

        var answer = await AnswerAsync(product, db, pricing, time, booker.CustomerId, ct);
        return answer.Result switch
        {
            Ok<List<PublicProductRates>> ok => ok,
            ValidationProblem invalid => invalid,
            _ => throw new InvalidOperationException("Unknown rates result."),
        };
    }

    private static async Task<Results<Ok<List<PublicProductRates>>, ValidationProblem>> AnswerAsync(
        string[]? product, AppDbContext db, IPricingService pricing, TimeProvider time, int? customerId, CancellationToken ct)
    {
        var slugs = (product ?? []).Select(s => s.Trim()).Where(s => s.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        if (slugs.Count > MaxProducts)
        {
            return ApiProblem.Validation(new Dictionary<string, string[]> { ["product"] = [$"Ask for at most {MaxProducts} products."] });
        }

        var products = await db.Products().AsNoTracking()
            .Where(p => p.IsActive && slugs.Contains(p.Slug))
            .Select(p => new { p.Id, p.Slug })
            .ToListAsync(ct);
        var today = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
        var found = await pricing.LowestDayRatesAsync(products.Select(p => p.Id).ToList(), today, ct, customerId);
        var branchIds = found.Select(r => r.BranchId).Distinct().ToList();
        var branches = await db.Branches().AsNoTracking()
            .Where(b => branchIds.Contains(b.Id))
            .Select(b => new { b.Id, b.Slug, b.Name })
            .ToDictionaryAsync(b => b.Id, ct);

        var answer = new List<PublicProductRates>();
        foreach (var slug in slugs)
        {
            var row = products.SingleOrDefault(p => p.Slug == slug);
            if (row is null)
            {
                continue;
            }

            var rates = found
                .Where(r => r.ProductId == row.Id)
                .Select(r => new PublicFromRate(
                    Money.Of(r.DayRate, r.Currency),
                    new PublicRateBranch(branches[r.BranchId].Slug, branches[r.BranchId].Name)))
                .ToList();
            answer.Add(new PublicProductRates(row.Slug, rates));
        }

        return TypedResults.Ok(answer);
    }
}
