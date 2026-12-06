namespace RentalMimic.Api.Modules.Pricing;

/// <summary>One product's rates from a price list, excluding tax.</summary>
public sealed record ProductRateCard(decimal? HalfDayRate, decimal DayRate, decimal WeekRate, decimal MonthRate, decimal MinimumCharge);

/// <summary>A product to price: how many units, at which rates.</summary>
public sealed record PricingLine(int ProductId, int Quantity, ProductRateCard Rates);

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
/// A priced line. <see cref="RentalCharge"/> is for one unit; <see cref="Gross"/> is for the
/// quantity, raised to the minimum charge when that is more.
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
    decimal Net);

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
    public static IReadOnlyList<ChargeUnitCount> CheapestUnits(int days, ProductRateCard rates)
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
            Consider(n, ChargeUnit.Month, Math.Max(0, n - DaysPerMonth), rates.MonthRate);
        }

        var counts = new Dictionary<ChargeUnit, int>();
        for (var n = days; n > 0;)
        {
            var unit = choice[n];
            counts[unit] = counts.GetValueOrDefault(unit) + 1;
            n = unit switch
            {
                ChargeUnit.Month => Math.Max(0, n - DaysPerMonth),
                ChargeUnit.Week => Math.Max(0, n - DaysPerWeek),
                _ => n - 1,
            };
        }

        return [.. new[] { ChargeUnit.Month, ChargeUnit.Week, ChargeUnit.Day }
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

    /// <summary>Totals, steps 1 to 3, for one line.</summary>
    private static PricedLine PriceLine(PricingInput input, PricingLine line)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(line.Quantity, 1);
        var rates = line.Rates;
        var time = ChargeableTimeFor(input.PickupLocal, input.ReturnLocal, rates.HalfDayRate is not null);
        IReadOnlyList<ChargeUnitCount> units = time.IsHalfDay
            ? [new ChargeUnitCount(ChargeUnit.HalfDay, 1, rates.HalfDayRate!.Value)]
            : CheapestUnits(time.Days, rates);
        var rentalCharge = units.Sum(u => u.Amount);

        var charged = rentalCharge * line.Quantity;
        var minimum = rates.MinimumCharge * line.Quantity;
        var gross = Math.Max(charged, minimum);
        var discount = RoundCents(gross * input.DiscountPercent / 100);
        return new PricedLine(line.ProductId, line.Quantity, time, units, rentalCharge, minimum > charged, gross, discount, gross - discount);
    }

    private static decimal RateOf(ChargeUnit unit, ProductRateCard rates) => unit switch
    {
        ChargeUnit.Month => rates.MonthRate,
        ChargeUnit.Week => rates.WeekRate,
        ChargeUnit.Day => rates.DayRate,
        _ => rates.HalfDayRate ?? throw new ArgumentOutOfRangeException(nameof(unit), unit, "No half-day rate."),
    };

    /// <summary>Half a cent rounds away from zero, as the design says; .NET's default would round to even.</summary>
    public static decimal RoundCents(decimal amount) => Math.Round(amount, 2, MidpointRounding.AwayFromZero);
}
