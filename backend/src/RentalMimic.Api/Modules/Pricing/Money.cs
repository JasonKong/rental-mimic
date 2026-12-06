using RentalMimic.Api.Modules.Branches;

namespace RentalMimic.Api.Modules.Pricing;

/// <summary>
/// Money in JSON: the amount as a string, such as <c>"123.45"</c>, so JavaScript never turns it
/// into floating point, and its currency.
/// </summary>
public sealed record Money(string Amount, Currency Currency)
{
    public static Money Of(decimal amount, Currency currency) => new(Amounts.Format(amount), currency);
}
