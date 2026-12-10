using System.ComponentModel;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Modules.Pricing;

namespace RentalMimic.Api.Modules.Shop;

/// <summary>
/// Something to offer when the choice is not free: a branch and a period (instants at that branch's
/// offset, the same length as the choice), how many days the pickup moved, and the band and list
/// price of the quantity asked for.
/// </summary>
public sealed record PublicAlternative(
    string Branch, string BranchName, DateTimeOffset From, DateTimeOffset To, int ShiftDays, PublicAvailabilityBand Band, PublicPrice? Price);

/// <summary>Alternatives for the public (M18): other branches on the same dates, or the same branch a few days either side.</summary>
public static class PublicAlternativeEndpoints
{
    /// <summary>How far the pickup moves, in days, either way.</summary>
    public const int MaxShiftDays = 7;

    public static RouteGroupBuilder MapPublicAlternatives(this RouteGroupBuilder publicApi)
    {
        publicApi.MapGet("/availability/alternatives", GetAsync).WithName("ListPublicAlternatives");
        return publicApi;
    }

    /// <summary>
    /// Up to five alternatives to a choice, nearest first (<see cref="AlternativeFinder"/>): the same
    /// dates (the same wall-clock times) at the other active branches, and the same branch with the
    /// pickup and return moved by up to seven days either way, for the same length. A candidate must
    /// be allowed (the branch open at both ends, the pickup not in the past or too far ahead) and have
    /// the quantity free. The choice itself is checked as M13's endpoint checks it. Never cached.
    /// </summary>
    private static async Task<Results<Ok<List<PublicAlternative>>, ValidationProblem>> GetAsync(
        [Description("The branch's slug.")] string branch,
        [Description("The product's slug.")] string product,
        [Description("How many units, 1 to 20.")] int quantity,
        [Description("The pickup, in the branch's local time without an offset, such as 2027-03-01T08:00.")] DateTime from,
        [Description("The return, in the branch's local time without an offset.")] DateTime to,
        HttpResponse response,
        AppDbContext db,
        IAvailabilityService availability,
        IPricingService pricing,
        IBranchCalendar calendar,
        TimeProvider time,
        CancellationToken ct)
    {
        response.Headers.CacheControl = "no-store";
        var errors = new Dictionary<string, string[]>();
        var branches = await db.Branches().AsNoTracking()
            .Where(b => b.IsActive)
            .Select(b => new { b.Id, b.Slug, b.Name, b.TimeZoneId })
            .ToListAsync(ct);
        var own = branches.SingleOrDefault(b => b.Slug == branch);
        var productRow = await db.Products().AsNoTracking()
            .Where(p => p.Slug == product && p.IsActive)
            .Select(p => new { p.Id })
            .SingleOrDefaultAsync(ct);
        if (own is null)
        {
            errors["branch"] = ["Choose a branch."];
        }

        if (productRow is null)
        {
            errors["product"] = ["Choose a product."];
        }

        if (quantity is < 1 or > PublicAvailabilityEndpoints.MaxQuantity)
        {
            errors["quantity"] = [$"Ask for 1 to {PublicAvailabilityEndpoints.MaxQuantity} units."];
        }

        if (errors.Count > 0 || own is null || productRow is null)
        {
            return ApiProblem.Validation(errors);
        }

        // The counts check the times' form, their order and the longest period first, as M13's endpoint does.
        if (await availability.CountAsync(new AvailabilityQuery(own.Id, productRow.Id, from, to), errors, ct) is null)
        {
            return ApiProblem.Validation(errors);
        }

        var now = time.GetUtcNow();
        var (period, periodErrors) = await BookingPeriod.CheckAsync(
            own.Id, own.TimeZoneId, from, to, PublicAvailabilityEndpoints.Fields, now, calendar, ct);
        if (period is null)
        {
            return ApiProblem.Validation(periodErrors);
        }

        var length = to - from;
        var candidates = new List<(AlternativeCandidate Candidate, int BranchId, DateTime From, DateTime To)>();

        // The same dates at the other branches, in their own wall-clock time.
        foreach (var other in branches.Where(b => b.Id != own.Id).OrderBy(b => b.Name, StringComparer.Ordinal).ThenBy(b => b.Id))
        {
            var (otherPeriod, _) = await BookingPeriod.CheckAsync(
                other.Id, other.TimeZoneId, from, to, PublicAvailabilityEndpoints.Fields, now, calendar, ct);
            if (otherPeriod is null)
            {
                continue;
            }

            var free = (await availability.FreeForPeriodsAsync(other.Id, productRow.Id, [otherPeriod.Value], ct))[0];
            candidates.Add((new AlternativeCandidate(other.Slug, other.Name, 0, AvailabilityBand.Of(free, quantity)), other.Id, from, to));
        }

        // The same branch, the pickup and return moved together: one read of the units and bookings for all of them.
        var shifts = Enumerable.Range(-MaxShiftDays, (2 * MaxShiftDays) + 1).Where(d => d != 0).ToList();
        var days = await calendar.GetAsync(
            own.Id, DateOnly.FromDateTime(from.AddDays(-MaxShiftDays)), DateOnly.FromDateTime(to.AddDays(MaxShiftDays)), ct)
            ?? throw new InvalidOperationException($"Branch {own.Id} has no calendar.");
        var allowed = new List<(int Shift, DateTime From, DateTime To, (DateTimeOffset Start, DateTimeOffset End) Period)>();
        foreach (var shift in shifts)
        {
            var shiftedFrom = from.AddDays(shift);
            var shiftedTo = shiftedFrom + length;
            var start = BranchTime.ToInstant(shiftedFrom, own.TimeZoneId);
            var end = BranchTime.ToInstant(shiftedTo, own.TimeZoneId);
            if (start is null || end is null || start < now || start > now.AddDays(HoldRules.MaxDaysAhead)
                || OpeningHoursRule.Check(days, shiftedFrom, shiftedTo, "from", "to").Count > 0)
            {
                continue;
            }

            allowed.Add((shift, shiftedFrom, shiftedTo, (start.Value, end.Value)));
        }

        var counts = await availability.FreeForPeriodsAsync(own.Id, productRow.Id, [.. allowed.Select(a => a.Period)], ct);
        for (var i = 0; i < allowed.Count; i++)
        {
            candidates.Add((
                new AlternativeCandidate(own.Slug, own.Name, allowed[i].Shift, AvailabilityBand.Of(counts[i], quantity)),
                own.Id,
                allowed[i].From,
                allowed[i].To));
        }

        var chosen = AlternativeFinder.Choose(candidates.Select(c => c.Candidate));
        var answer = new List<PublicAlternative>();
        foreach (var pick in chosen)
        {
            var source = candidates.First(c => c.Candidate == pick);
            var zone = branches.First(b => b.Id == source.BranchId).TimeZoneId;
            var priced = await pricing.ListPricesAsync(new ListPriceQuery(source.BranchId, source.From, source.To, [productRow.Id], quantity), ct);
            PublicPrice? price = null;
            if (priced.Quotes.TryGetValue(productRow.Id, out var quote))
            {
                price = PublicAvailabilityEndpoints.ToPrice(quote);
            }

            answer.Add(new PublicAlternative(
                pick.Branch,
                pick.BranchName,
                BranchTime.AtBranch(BranchTime.ToInstant(source.From, zone)!.Value, zone),
                BranchTime.AtBranch(BranchTime.ToInstant(source.To, zone)!.Value, zone),
                pick.ShiftDays,
                pick.Band,
                price));
        }

        return TypedResults.Ok(answer);
    }
}
