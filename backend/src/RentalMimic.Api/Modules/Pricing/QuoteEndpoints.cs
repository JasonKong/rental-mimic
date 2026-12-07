using FluentValidation;
using Microsoft.AspNetCore.Http.HttpResults;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Infrastructure.Validation;
using RentalMimic.Api.Modules.Branches;

namespace RentalMimic.Api.Modules.Pricing;

/// <summary>
/// A quote request. <c>pickupAt</c> and <c>returnAt</c> are the branch's local time in whole
/// minutes, without an offset, such as <c>2027-03-01T08:00</c>.
/// </summary>
public sealed record QuoteRequest(int BranchId, DateTime PickupAt, DateTime ReturnAt, IReadOnlyList<QuoteLineRequest> Lines, int? CustomerId = null);

/// <summary>A price list: a region's, the default (neither), or one customer's own (M9).</summary>
public sealed record QuotePriceList(int Id, string Name, int? RegionId, DateOnly ValidFrom, int? CustomerId);

/// <summary>Part of a line's breakdown, such as <c>2 × Day at 180.00</c>.</summary>
public sealed record QuoteUnit(ChargeUnit Unit, int Count, Money Rate, Money Amount);

/// <summary>
/// One priced line. <c>rentalCharge</c> and <c>minimumCharge</c> are for one unit; <c>gross</c>
/// is for the quantity, raised to the minimum charge when that is more. <c>rate</c> says which
/// rate gave the rental charge, and <c>priceList</c> which list the rates came from (M9): a line
/// from the customer's own list has no discount.
/// </summary>
public sealed record QuoteLine(
    int ProductId,
    string Sku,
    string ProductName,
    int Quantity,
    bool IsHalfDay,
    int ChargeableDays,
    AppliedRate Rate,
    QuotePriceList PriceList,
    IReadOnlyList<QuoteUnit> Units,
    Money RentalCharge,
    Money MinimumCharge,
    bool MinimumChargeApplied,
    Money Gross,
    Money Discount,
    Money Net);

/// <summary>
/// The price and its working. The times are instants at the branch's offset. <c>priceList</c> is
/// the regional or default list, which must apply; each line names the list it was priced from.
/// Nothing is saved.
/// </summary>
public sealed record QuoteResponse(
    int BranchId,
    string BranchCode,
    string BranchName,
    DateTimeOffset PickupAt,
    DateTimeOffset ReturnAt,
    int? CustomerId,
    string? CustomerCode,
    string? CustomerName,
    decimal DiscountPercent,
    Currency Currency,
    decimal TaxRate,
    QuotePriceList PriceList,
    IReadOnlyList<QuoteLine> Lines,
    Money Gross,
    Money Discount,
    Money Subtotal,
    Money Tax,
    Money Total);

/// <summary>Rates to raise or lower by <c>percent</c>, from -50 to 100.</summary>
public sealed record AdjustRatesRequest(decimal Percent, IReadOnlyList<PriceRateInput> Rates);

/// <summary>The rates in the order they were sent, rounded to cents.</summary>
public sealed record AdjustRatesResponse(IReadOnlyList<PriceRateInput> Rates);

public static class QuoteRules
{
    public const int MaxLines = 50;
    public const int MaxQuantity = 20;

    /// <summary>The longest period a quote, like a hold or an order, can cover.</summary>
    public const int MaxDays = 365;

    public const string LocalTimeMessage =
        "Use the branch's local time in whole minutes, without an offset, such as 2027-03-01T08:00.";
}

public sealed class QuoteRequestValidator : AbstractValidator<QuoteRequest>
{
    public QuoteRequestValidator()
    {
        RuleFor(q => q.BranchId).GreaterThan(0).WithMessage("Choose a branch.");
        RuleFor(q => q.CustomerId).GreaterThan(0).When(q => q.CustomerId is not null).WithMessage("Choose a customer.");
        RuleFor(q => q.PickupAt).Must(BranchTime.IsLocalMinute).WithMessage(QuoteRules.LocalTimeMessage);
        RuleFor(q => q.ReturnAt).Cascade(CascadeMode.Stop)
            .Must(BranchTime.IsLocalMinute).WithMessage(QuoteRules.LocalTimeMessage)
            .GreaterThan(q => q.PickupAt).WithMessage("Return after the pickup.")
            .Must((q, end) => end - q.PickupAt <= TimeSpan.FromDays(QuoteRules.MaxDays))
            .WithMessage($"Cover at most {QuoteRules.MaxDays} days.");
        RuleFor(q => q.Lines).Must(lines => lines.Count is >= 1 and <= QuoteRules.MaxLines)
            .WithMessage($"Add 1 to {QuoteRules.MaxLines} products.");
        RuleForEach(q => q.Lines).ChildRules(line =>
        {
            line.RuleFor(l => l.ProductId).GreaterThan(0).WithMessage("Choose a product.");
            line.RuleFor(l => l.Quantity).InclusiveBetween(1, QuoteRules.MaxQuantity)
                .WithMessage($"Quote 1 to {QuoteRules.MaxQuantity} units.");
        });
        RuleFor(q => q.Lines).Custom((lines, context) =>
        {
            var seen = new HashSet<int>();
            for (var i = 0; i < lines.Count; i++)
            {
                if (lines[i].ProductId > 0 && !seen.Add(lines[i].ProductId))
                {
                    context.AddFailure($"Lines[{i}].ProductId", "This product is already listed.");
                }
            }
        });
    }
}

public sealed class AdjustRatesRequestValidator : AbstractValidator<AdjustRatesRequest>
{
    public AdjustRatesRequestValidator()
    {
        RuleFor(r => r.Percent).Must(RateAdjustment.IsPercent)
            .WithMessage("Use -50 to 100 percent, to two decimal places.");
        RuleFor(r => r.Rates).Must(rates => rates.Count is >= 1 and <= PriceListRules.MaxRates)
            .WithMessage($"Send 1 to {PriceListRules.MaxRates:N0} products.");
        RuleForEach(r => r.Rates).SetValidator(new PriceRateInputValidator());
    }
}

/// <summary>
/// Pricing that saves nothing. Every signed-in user may get a quote for any active branch, as they
/// may read every price list. Adjusting rates serves the price list editor, so it needs an admin.
/// </summary>
public static class QuoteEndpoints
{
    public static RouteGroupBuilder MapQuotes(this RouteGroupBuilder api)
    {
        var pricing = api.MapGroup("/pricing").WithTags("Pricing");

        pricing.MapPost("/quote", QuoteAsync)
            .WithName("GetQuote")
            .WithValidation<QuoteRequest>()
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
        pricing.MapPost("/adjust-rates", AdjustRates)
            .WithName("AdjustRates")
            .RequireAuthorization(Policies.Admin)
            .WithValidation<AdjustRatesRequest>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        return api;
    }

    /// <summary>
    /// Prices the lines from the price list that applies to the branch's region on the pickup
    /// date. 422 <c>NO_PRICE</c> when no list applies or a product has no rate in it.
    /// </summary>
    private static async Task<Results<Ok<QuoteResponse>, ProblemHttpResult, ValidationProblem>> QuoteAsync(
        QuoteRequest request, IPricingService pricing, CancellationToken ct)
    {
        var result = await pricing.QuoteAsync(
            new QuoteQuery(request.BranchId, request.PickupAt, request.ReturnAt, request.Lines, request.CustomerId), ct);
        return result switch
        {
            QuoteResult.Priced priced => TypedResults.Ok(ToResponse(priced.Quote)),
            QuoteResult.Invalid invalid => ApiProblem.Validation(invalid.Errors),
            QuoteResult.NoPrice noPrice => ApiProblem.Create(
                StatusCodes.Status422UnprocessableEntity, ErrorCodes.NoPrice, "There is no price for this quote.", noPrice.Detail),
            _ => throw new InvalidOperationException($"Unknown quote result {result}."),
        };
    }

    /// <summary>The price list editor's "+x %": the server does the arithmetic, so the browser never does.</summary>
    private static Ok<AdjustRatesResponse> AdjustRates(AdjustRatesRequest request) =>
        TypedResults.Ok(new AdjustRatesResponse([.. request.Rates.Select(rate =>
        {
            var adjusted = RateAdjustment.Apply(
                new ProductRateCard(
                    Amounts.ParseOrNull(rate.HalfDayRate),
                    Amounts.ParseOrNull(rate.DayRate)!.Value,
                    Amounts.ParseOrNull(rate.WeekRate)!.Value,
                    Amounts.ParseOrNull(rate.MonthRate)!.Value,
                    Amounts.ParseOrNull(rate.MinimumCharge)!.Value,
                    Amounts.ParseOrNull(rate.WeekendRate),
                    Amounts.ParseOrNull(rate.LongTermRate)),
                request.Percent);
            return new PriceRateInput(
                rate.ProductId,
                Amounts.Format(adjusted.DayRate),
                Amounts.Format(adjusted.WeekRate),
                Amounts.Format(adjusted.MonthRate),
                Amounts.Format(adjusted.MinimumCharge),
                adjusted.HalfDayRate is { } halfDay ? Amounts.Format(halfDay) : null,
                adjusted.WeekendRate is { } weekend ? Amounts.Format(weekend) : null,
                adjusted.LongTermRate is { } longTerm ? Amounts.Format(longTerm) : null);
        })]));

    private static QuoteResponse ToResponse(PricedQuote priced)
    {
        var currency = priced.Currency;
        Money M(decimal amount) => Money.Of(amount, currency);
        var quote = priced.Quote;
        var lines = quote.Lines.Select((line, i) =>
        {
            var product = priced.Products[i];
            return new QuoteLine(
                product.ProductId,
                product.Sku,
                product.Name,
                line.Quantity,
                line.Time.IsHalfDay,
                line.Time.Days,
                line.Rate,
                ToList(product.PriceList),
                [.. line.Units.Select(u => new QuoteUnit(u.Unit, u.Count, M(u.Rate), M(u.Amount)))],
                M(line.RentalCharge),
                M(product.Rates.MinimumCharge),
                line.MinimumChargeApplied,
                M(line.Gross),
                M(line.Discount),
                M(line.Net));
        }).ToList();

        return new QuoteResponse(
            priced.Branch.Id,
            priced.Branch.Code,
            priced.Branch.Name,
            priced.PickupAt,
            priced.ReturnAt,
            priced.Customer?.Id,
            priced.Customer?.Code,
            priced.Customer?.Name,
            priced.Customer?.DiscountPercent ?? 0,
            currency,
            priced.TaxRate,
            ToList(priced.PriceList),
            lines,
            M(quote.Gross),
            M(quote.Discount),
            M(quote.Subtotal),
            M(quote.Tax),
            M(quote.Total));
    }

    private static QuotePriceList ToList(AppliedPriceList list) =>
        new(list.Id, list.Name, list.RegionId, list.ValidFrom, list.CustomerId);
}
