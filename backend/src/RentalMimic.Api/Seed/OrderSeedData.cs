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

/// <summary>A closed order's credit note (M21): none, one whose money was given back, or one whose refund is still owed.</summary>
public enum SeedCredit
{
    None,
    Refunded,
    RefundOwed,

    /// <summary>A credit note that was a mistake and was taken back by a debit note (M22).</summary>
    Reversed,
}

/// <summary>What a seeded order's money looks like (M16).</summary>
public enum SeedMoney
{
    /// <summary>Nothing taken, and no charge.</summary>
    None,

    /// <summary>A closed order paid in full by card, and invoiced.</summary>
    Paid,

    /// <summary>A closed order paid 20.00 too much in cash, which the branch gave back, and invoiced.</summary>
    PaidWithRefund,

    /// <summary>A returned order with a charge of 100.00 before tax (for its damaged unit if it has one), still to be paid.</summary>
    DamageCharge,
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
    int UnitsBack = 0,
    SeedMoney Money = SeedMoney.None,
    SeedCredit Credit = SeedCredit.None,
    bool DebitNote = false);

/// <summary>
/// Orders in every status at every branch, so the order list, the order page and the branch board
/// have something to show on the day the seed runs: quotes (one about to expire), reserved orders
/// due today and later, orders on rent (one overdue, with its unit due out again tomorrow, which
/// the board shows as a conflict, and one with one of its two units back), a returned order with a damaged unit, closed orders (one
/// returned late, and ten more, one in each of the ten weeks before), each paid and invoiced (one overpaid, with the difference refunded; two of them with a credit note,
/// one refunded and one whose refund is still owed), a damage
/// charge on the returned order, and cancelled ones.
/// </summary>
public static class OrderSeedData
{
    /// <summary>In the order they are made; an order that prefers another's unit comes right after it.</summary>
    public static readonly IReadOnlyList<OrderSeed> Orders =
    [
        new(SeedOrderStage.OnRent, -4, -1, Notes: "Customer asked for an extra day by phone."),
        new(SeedOrderStage.Reserved, 1, 2, SameUnitAs: 0),
        new(SeedOrderStage.Closed, -14, -10, Lines: 2, ReturnedLate: true, Money: SeedMoney.Paid, Credit: SeedCredit.Refunded),
        new(SeedOrderStage.Closed, -9, -8, Money: SeedMoney.PaidWithRefund, Credit: SeedCredit.RefundOwed),
        new(SeedOrderStage.Returned, -6, -2, DamageNote: "Cracked side mirror", Money: SeedMoney.DamageCharge),
        new(SeedOrderStage.OnRent, -2, 2, Quantity: 2, UnitsBack: 1),
        new(SeedOrderStage.Reserved, 0, 2, Notes: "Deliver to the site gate before 09:00."),
        new(SeedOrderStage.Reserved, 3, 7, Lines: 2),
        new(SeedOrderStage.CancelledReservation, 6, 8, Reason: "Customer postponed the job"),
        new(SeedOrderStage.CancelledQuote, 9, 10),
        new(SeedOrderStage.Quote, 7, 10, Quantity: 2),
        new(SeedOrderStage.Quote, 5, 6, QuoteAgeDays: 12),
        .. History(),
    ];

    /// <summary>The weeks of closed, invoiced orders before the seed runs (M17), one a week.</summary>
    public const int HistoryWeeks = 10;

    /// <summary>
    /// A closed, invoiced order in each of the ten weeks before the first of the others (M17), a
    /// two-line one every third week, so a month of revenue has more than a couple of orders. Every
    /// fourth is paid with a refund of the 20.00 overpaid.
    /// </summary>
    private static IEnumerable<OrderSeed> History() =>
        Enumerable.Range(0, HistoryWeeks).Select(week => new OrderSeed(
            SeedOrderStage.Closed,
            -(21 + (7 * week)),
            -(20 + (7 * week)),
            Lines: week % 3 == 2 ? 2 : 1,
            Money: week % 4 == 3 ? SeedMoney.PaidWithRefund : SeedMoney.Paid,
            Credit: week == 1 ? SeedCredit.Reversed : SeedCredit.None,
            DebitNote: week == 2));
}
