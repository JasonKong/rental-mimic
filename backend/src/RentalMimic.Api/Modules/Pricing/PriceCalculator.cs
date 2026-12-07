namespace RentalMimic.Api.Modules.Pricing;

/// <summary>
/// One product's rates from a price list, excluding tax. Two are optional (M9): a hire inside one
/// weekend window costs at most <paramref name="WeekendRate"/> per unit, and
/// <paramref name="LongTermRate"/> is a rate per 28 days for hires of 84 days or more.
/// </summary>
public sealed record ProductRateCard(
    decimal? HalfDayRate,
    decimal DayRate,
    decimal WeekRate,
    decimal MonthRate,
    decimal MinimumCharge,
    decimal? WeekendRate = null,
    decimal? LongTermRate = null);

/// <summary>Some of a line's units that come back together: how many, and when, on the branch's clock.</summary>
public sealed record PricingPart(int Quantity, DateTime ReturnLocal);

/// <summary>
/// A product to price: how many units, at which rates. Without <paramref name="Parts"/> every unit
/// comes back at the input's return; with them, each part's units come back at its own (M8), and
/// the parts' quantities add up to <paramref name="Quantity"/>. A line priced from a customer's own
/// list is not <paramref name="Discounted"/> (M9): its rates are already the customer's.
/// </summary>
public sealed record PricingLine(
    int ProductId, int Quantity, ProductRateCard Rates, IReadOnlyList<PricingPart>? Parts = null, bool Discounted = true);

/// <summary>
/// Everything a price depends on. The times are the branch's local wall clock, so a day across a
/// daylight saving change is still one day. <see cref="DiscountPercent"/> is 12.5 for 12.5 %;
/// <see cref="TaxRate"/> is 0.15 for 15 %.
/// </summary>
public sealed record PricingInput(
    DateTime PickupLocal, DateTime ReturnLocal, IReadOnlyList<PricingLine> Lines, decimal DiscountPercent, decimal TaxRate);

public enum ChargeUnit
{
    HalfDay,
    Day,
    Week,
    Month,

    /// <summary>One weekend window, at the weekend rate (M9).</summary>
    Weekend,

    /// <summary>28 days at the long-term rate, for a hire of 84 days or more (M9).</summary>
    LongTermMonth,
}

/// <summary>Which of a product's rates gave a line or a part its rental charge (M9).</summary>
public enum AppliedRate
{
    /// <summary>The half day, or the cheapest combination of days, weeks and months.</summary>
    Standard,

    Weekend,

    LongTerm,
}

/// <summary>Part of a line's breakdown, such as <c>2 × day at 180.00</c>.</summary>
public sealed record ChargeUnitCount(ChargeUnit Unit, int Count, decimal Rate)
{
    public decimal Amount => Count * Rate;
}

/// <summary>What a line is billed for: one half day, or a number of chargeable days.</summary>
public sealed record ChargeableTime(bool IsHalfDay, int Days)
{
    public static ChargeableTime HalfDay { get; } = new(true, 0);

    public static ChargeableTime OfDays(int days) => new(false, days);
}

/// <summary>
/// A priced part of a line: its units' chargeable time and working, and <see cref="RentalCharge"/>
/// for one unit. <see cref="Gross"/> is for its units, each raised to the minimum charge when
/// that is more.
/// </summary>
public sealed record PricedPart(
    int Quantity,
    DateTime ReturnLocal,
    ChargeableTime Time,
    IReadOnlyList<ChargeUnitCount> Units,
    decimal RentalCharge,
    bool MinimumChargeApplied,
    decimal Gross)
{
    public AppliedRate Rate => PriceCalculator.RateOf(Units.Select(u => u.Unit));
}

/// <summary>
/// A priced line. <see cref="RentalCharge"/> is for one unit; <see cref="Gross"/> is for the
/// quantity, raised to the minimum charge when that is more. A line priced in parts has the
/// gross of its parts, and its time, working and rental charge are those of its last part, the
/// one that comes back latest; <see cref="Parts"/> lists them all, in the order they were given. A
/// line priced for one period has one part.
/// </summary>
public sealed record PricedLine(
    int ProductId,
    int Quantity,
    ChargeableTime Time,
    IReadOnlyList<ChargeUnitCount> Units,
    decimal RentalCharge,
    bool MinimumChargeApplied,
    decimal Gross,
    decimal Discount,
    decimal Net,
    IReadOnlyList<PricedPart> Parts)
{
    public AppliedRate Rate => PriceCalculator.RateOf(Units.Select(u => u.Unit));
}

/// <summary>
/// The working and the totals. <see cref="Gross"/> and <see cref="Discount"/> add up the lines;
/// <see cref="Subtotal"/> is the sum of the lines' nets, and <see cref="Total"/> adds the tax.
/// </summary>
public sealed record PriceQuote(
    IReadOnlyList<PricedLine> Lines, decimal Gross, decimal Discount, decimal Subtotal, decimal Tax, decimal Total);

/// <summary>
/// The pricing rules of the design's M4 section, with no database and no clock. Amounts are
/// rounded at two steps only: each line's discount, and the tax.
/// </summary>
public static class PriceCalculator
{
    public static readonly TimeSpan GracePeriod = TimeSpan.FromMinutes(60);
    public static readonly TimeSpan HalfDayLimit = TimeSpan.FromHours(4);
    public const int DaysPerWeek = 7;
    public const int DaysPerMonth = 28;

    /// <summary>The weekend window opens at this time on a Friday, on the branch's clock (M9).</summary>
    public static readonly TimeSpan WeekendOpensAt = TimeSpan.FromHours(12);

    /// <summary>The window closes this many days after it opens: at 12:00 on the Monday.</summary>
    public const int DaysPerWeekend = 3;

    /// <summary>The shortest hire the long-term rate is for: three months of 28 days (M9).</summary>
    public const int LongTermDays = 3 * DaysPerMonth;

    /// <summary>Ten years; the API allows far less, and this bounds the work.</summary>
    public const int MaxChargeableDays = 3660;

    public static PriceQuote Calculate(PricingInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.DiscountPercent is < 0 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(input), input.DiscountPercent, "The discount is a percentage from 0 to 100.");
        }

        if (input.TaxRate < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(input), input.TaxRate, "The tax rate cannot be negative.");
        }

        var lines = input.Lines.Select(line => PriceLine(input, line)).ToList();
        var subtotal = lines.Sum(l => l.Net);
        var tax = RoundCents(subtotal * input.TaxRate);
        return new PriceQuote(lines, lines.Sum(l => l.Gross), lines.Sum(l => l.Discount), subtotal, tax, subtotal + tax);
    }

    /// <summary>
    /// Chargeable time, steps 1 to 4: the wall-clock duration less the grace period; a half day
    /// when that leaves 4 hours or less and the product has a half-day rate; otherwise whole
    /// 24-hour periods, rounded up, and at least one.
    /// </summary>
    public static ChargeableTime ChargeableTimeFor(DateTime pickupLocal, DateTime returnLocal, bool hasHalfDayRate)
    {
        var duration = returnLocal - pickupLocal;
        if (duration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(returnLocal), returnLocal, "The return must be after the pickup.");
        }

        var chargeable = duration - GracePeriod;
        if (chargeable <= HalfDayLimit && hasHalfDayRate)
        {
            return ChargeableTime.HalfDay;
        }

        var days = Math.Max(1, (chargeable.Ticks + TimeSpan.TicksPerDay - 1) / TimeSpan.TicksPerDay);
        if (days > MaxChargeableDays)
        {
            throw new ArgumentOutOfRangeException(nameof(returnLocal), returnLocal, $"A hire is at most {MaxChargeableDays} days.");
        }

        return ChargeableTime.OfDays((int)days);
    }

    /// <summary>
    /// The cheapest combination of days, weeks (7) and months (28) that covers
    /// <paramref name="days"/>; a week or a month may cover more days than remain. Of two
    /// combinations that cost the same, the one with fewer units wins; a tie after that goes to
    /// the smaller unit. Listed months first.
    /// </summary>
    public static IReadOnlyList<ChargeUnitCount> CheapestUnits(int days, ProductRateCard rates) =>
        CheapestUnits(days, rates, ChargeUnit.Month, rates.MonthRate);

    /// <summary>
    /// The long-term working (M9): the cheapest combination of days, weeks and long-term months
    /// for <paramref name="days"/>, or for 84 days when that is longer, so a shorter hire never
    /// costs more than 84 days at the long-term rate. Null without a long-term rate.
    /// </summary>
    public static IReadOnlyList<ChargeUnitCount>? LongTermUnits(int days, ProductRateCard rates) =>
        rates.LongTermRate is { } longTerm
            ? CheapestUnits(Math.Max(days, LongTermDays), rates, ChargeUnit.LongTermMonth, longTerm)
            : null;

    private static IReadOnlyList<ChargeUnitCount> CheapestUnits(int days, ProductRateCard rates, ChargeUnit monthUnit, decimal monthRate)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(days, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(days, MaxChargeableDays);

        var cost = new decimal[days + 1];
        var units = new int[days + 1];
        var choice = new ChargeUnit[days + 1];
        for (var n = 1; n <= days; n++)
        {
            cost[n] = decimal.MaxValue;
            Consider(n, ChargeUnit.Day, n - 1, rates.DayRate);
            Consider(n, ChargeUnit.Week, Math.Max(0, n - DaysPerWeek), rates.WeekRate);
            Consider(n, monthUnit, Math.Max(0, n - DaysPerMonth), monthRate);
        }

        var counts = new Dictionary<ChargeUnit, int>();
        for (var n = days; n > 0;)
        {
            var unit = choice[n];
            counts[unit] = counts.GetValueOrDefault(unit) + 1;
            n = unit switch
            {
                ChargeUnit.Month or ChargeUnit.LongTermMonth => Math.Max(0, n - DaysPerMonth),
                ChargeUnit.Week => Math.Max(0, n - DaysPerWeek),
                _ => n - 1,
            };
        }

        return [.. new[] { monthUnit, ChargeUnit.Week, ChargeUnit.Day }
            .Where(counts.ContainsKey)
            .Select(unit => new ChargeUnitCount(unit, counts[unit], RateOf(unit, rates)))];

        void Consider(int n, ChargeUnit unit, int from, decimal rate)
        {
            var candidate = cost[from] + rate;
            if (candidate < cost[n] || (candidate == cost[n] && units[from] + 1 < units[n]))
            {
                cost[n] = candidate;
                units[n] = units[from] + 1;
                choice[n] = unit;
            }
        }
    }

    /// <summary>
    /// Whether a hire lies inside one weekend window, from 12:00 on a Friday to 12:00 on the
    /// Monday after, on the branch's wall clock. The return is compared less the grace period, so
    /// a return at 13:00 on the Monday is inside.
    /// </summary>
    public static bool IsWeekendHire(DateTime pickupLocal, DateTime returnLocal)
    {
        var sinceFriday = ((int)pickupLocal.DayOfWeek - (int)DayOfWeek.Friday + 7) % 7;
        var opens = pickupLocal.Date.AddDays(-sinceFriday) + WeekendOpensAt;
        if (opens > pickupLocal)
        {
            opens = opens.AddDays(-7);
        }

        var closes = opens.AddDays(DaysPerWeekend);
        return pickupLocal < closes && returnLocal - GracePeriod <= closes;
    }

    /// <summary>The rate a working was charged at, from its units.</summary>
    public static AppliedRate RateOf(IEnumerable<ChargeUnit> units)
    {
        var list = units as IReadOnlyCollection<ChargeUnit> ?? [.. units];
        return list.Contains(ChargeUnit.Weekend) ? AppliedRate.Weekend
            : list.Contains(ChargeUnit.LongTermMonth) ? AppliedRate.LongTerm
            : AppliedRate.Standard;
    }

    /// <summary>
    /// Totals, steps 1 to 3, for one line: each part priced for its own period, with the minimum
    /// charge per unit, and the discount on the sum of the parts.
    /// </summary>
    private static PricedLine PriceLine(PricingInput input, PricingLine line)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(line.Quantity, 1);
        var wanted = line.Parts ?? [new PricingPart(line.Quantity, input.ReturnLocal)];
        if (wanted.Count == 0 || wanted.Any(p => p.Quantity < 1) || wanted.Sum(p => p.Quantity) != line.Quantity)
        {
            throw new ArgumentException("A line's parts have at least one unit each, and add up to its quantity.", nameof(line));
        }

        var parts = wanted.Select(part => PricePart(input.PickupLocal, part, line.Rates)).ToList();
        var last = parts.MaxBy(p => p.ReturnLocal)!;
        var gross = parts.Sum(p => p.Gross);
        var discount = line.Discounted ? RoundCents(gross * input.DiscountPercent / 100) : 0m;
        return new PricedLine(
            line.ProductId,
            line.Quantity,
            last.Time,
            last.Units,
            last.RentalCharge,
            parts.Any(p => p.MinimumChargeApplied),
            gross,
            discount,
            gross - discount,
            parts);
    }

    private static PricedPart PricePart(DateTime pickupLocal, PricingPart part, ProductRateCard rates)
    {
        var time = ChargeableTimeFor(pickupLocal, part.ReturnLocal, rates.HalfDayRate is not null);
        var units = time.IsHalfDay
            ? HalfDayUnits(pickupLocal, part.ReturnLocal, rates)
            : DayUnits(time.Days, pickupLocal, part.ReturnLocal, rates);

        var rentalCharge = units.Sum(u => u.Amount);
        var charged = rentalCharge * part.Quantity;
        var minimum = rates.MinimumCharge * part.Quantity;
        return new PricedPart(part.Quantity, part.ReturnLocal, time, units, rentalCharge, minimum > charged, Math.Max(charged, minimum));
    }

    /// <summary>
    /// A half day at the half-day rate, but never more than one chargeable day would cost (M9):
    /// where a week, a month or 84 days at the long-term rate cost less than the half-day rate,
    /// the half day costs that, so a longer hire never costs less.
    /// </summary>
    private static IReadOnlyList<ChargeUnitCount> HalfDayUnits(DateTime pickupLocal, DateTime returnLocal, ProductRateCard rates)
    {
        var halfDay = rates.HalfDayRate ?? throw new InvalidOperationException("Only a product with a half-day rate is billed a half day.");
        var oneDay = DayUnits(1, pickupLocal, returnLocal, rates);
        return halfDay <= oneDay.Sum(u => u.Amount) ? [new ChargeUnitCount(ChargeUnit.HalfDay, 1, halfDay)] : oneDay;
    }

    /// <summary>
    /// The cheapest working for whole chargeable days. The weekend and long-term rates compete
    /// with it, each winning only when it is cheaper than what came before: on a tie the standard
    /// working stays, and a weekend stays over a long-term working.
    /// </summary>
    private static IReadOnlyList<ChargeUnitCount> DayUnits(int days, DateTime pickupLocal, DateTime returnLocal, ProductRateCard rates)
    {
        var units = CheapestUnits(days, rates);
        if (rates.WeekendRate is { } weekend
            && weekend < units.Sum(u => u.Amount)
            && IsWeekendHire(pickupLocal, returnLocal))
        {
            units = [new ChargeUnitCount(ChargeUnit.Weekend, 1, weekend)];
        }

        if (LongTermUnits(days, rates) is { } longTerm && longTerm.Sum(u => u.Amount) < units.Sum(u => u.Amount))
        {
            units = longTerm;
        }

        return units;
    }

    private static decimal RateOf(ChargeUnit unit, ProductRateCard rates) => unit switch
    {
        ChargeUnit.Month => rates.MonthRate,
        ChargeUnit.Week => rates.WeekRate,
        ChargeUnit.Day => rates.DayRate,
        ChargeUnit.Weekend => rates.WeekendRate ?? throw new ArgumentOutOfRangeException(nameof(unit), unit, "No weekend rate."),
        ChargeUnit.LongTermMonth => rates.LongTermRate ?? throw new ArgumentOutOfRangeException(nameof(unit), unit, "No long-term rate."),
        _ => rates.HalfDayRate ?? throw new ArgumentOutOfRangeException(nameof(unit), unit, "No half-day rate."),
    };

    /// <summary>Half a cent rounds away from zero, as the design says; .NET's default would round to even.</summary>
    public static decimal RoundCents(decimal amount) => Math.Round(amount, 2, MidpointRounding.AwayFromZero);
}
