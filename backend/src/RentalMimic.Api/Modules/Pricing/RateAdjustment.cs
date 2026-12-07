namespace RentalMimic.Api.Modules.Pricing;

/// <summary>
/// The price list editor's "+x %": every rate times (1 + x / 100), rounded to cents half away
/// from zero. From -50 % every rate above zero stays at least a cent, a half-day rate stays at
/// most the day rate, a weekend rate at least the day rate and a long-term rate at most the month
/// rate, because rounding never reverses an order.
/// </summary>
public static class RateAdjustment
{
    public const decimal MinPercent = -50;
    public const decimal MaxPercent = 100;

    public static bool IsPercent(decimal percent) =>
        percent is >= MinPercent and <= MaxPercent && decimal.Round(percent, 2) == percent;

    public static ProductRateCard Apply(ProductRateCard rates, decimal percent)
    {
        if (!IsPercent(percent))
        {
            throw new ArgumentOutOfRangeException(nameof(percent), percent, "Use -50 to 100 percent, to two decimal places.");
        }

        var factor = 1 + (percent / 100);
        return new ProductRateCard(
            rates.HalfDayRate is { } halfDay ? Adjust(halfDay) : null,
            Adjust(rates.DayRate),
            Adjust(rates.WeekRate),
            Adjust(rates.MonthRate),
            Adjust(rates.MinimumCharge),
            rates.WeekendRate is { } weekend ? Adjust(weekend) : null,
            rates.LongTermRate is { } longTerm ? Adjust(longTerm) : null);

        decimal Adjust(decimal amount) => PriceCalculator.RoundCents(amount * factor);
    }
}
