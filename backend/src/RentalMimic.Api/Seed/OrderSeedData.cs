namespace RentalMimic.Api.Seed;

/// <summary>Where a seeded order's story ends.</summary>
public enum SeedOrderStage
{
    Quote,
    Reserved,
    OnRent,
    Returned,
    Closed,

    /// <summary>A quote cancelled before it was confirmed.</summary>
    CancelledQuote,

    /// <summary>A reserved order cancelled, which released its units.</summary>
    CancelledReservation,
}

/// <summary>
/// One order that every branch gets. Days count from the day the seed runs at the branch and move
/// to the nearest open day: later for today and the days ahead, earlier for the days before. A
/// pickup is an hour after opening and a return an hour before closing.
/// </summary>
/// <param name="SameUnitAs">The index of an earlier order whose first unit this one prefers.</param>
/// <param name="UnitsBack">For an order on rent, how many of its units came back already (M8).</param>
public sealed record OrderSeed(
    SeedOrderStage Stage,
    int PickupDay,
    int ReturnDay,
    int Quantity = 1,
    int Lines = 1,
    int QuoteAgeDays = 0,
    bool ReturnedLate = false,
    string? DamageNote = null,
    int? SameUnitAs = null,
    string? Reason = null,
    string? Notes = null,
    int UnitsBack = 0);

/// <summary>
/// Orders in every status at every branch, so the order list, the order page and the branch board
/// have something to show on the day the seed runs: quotes (one about to expire), reserved orders
/// due today and later, orders on rent (one overdue, with its unit due out again tomorrow, which
/// the board shows as a conflict, and one with one of its two units back), a returned order with a damaged unit, closed orders (one
/// returned late) and cancelled ones.
/// </summary>
public static class OrderSeedData
{
    /// <summary>In the order they are made; an order that prefers another's unit comes right after it.</summary>
    public static readonly IReadOnlyList<OrderSeed> Orders =
    [
        new(SeedOrderStage.OnRent, -4, -1, Notes: "Customer asked for an extra day by phone."),
        new(SeedOrderStage.Reserved, 1, 2, SameUnitAs: 0),
        new(SeedOrderStage.Closed, -14, -10, Lines: 2, ReturnedLate: true),
        new(SeedOrderStage.Closed, -9, -8),
        new(SeedOrderStage.Returned, -6, -2, DamageNote: "Cracked side mirror"),
        new(SeedOrderStage.OnRent, -2, 2, Quantity: 2, UnitsBack: 1),
        new(SeedOrderStage.Reserved, 0, 2, Notes: "Deliver to the site gate before 09:00."),
        new(SeedOrderStage.Reserved, 3, 7, Lines: 2),
        new(SeedOrderStage.CancelledReservation, 6, 8, Reason: "Customer postponed the job"),
        new(SeedOrderStage.CancelledQuote, 9, 10),
        new(SeedOrderStage.Quote, 7, 10, Quantity: 2),
        new(SeedOrderStage.Quote, 5, 6, QuoteAgeDays: 12),
    ];
}
