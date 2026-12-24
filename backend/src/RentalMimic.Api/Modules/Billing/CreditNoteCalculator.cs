namespace RentalMimic.Api.Modules.Billing;

/// <summary>Which part of an invoice a credit takes from.</summary>
public enum CreditLineKind
{
    Hire,
    Charge,
}

/// <summary>A net amount to credit on one line of an invoice: <c>Index</c> counts its hire lines or its charges from 0.</summary>
public sealed record CreditRequest(CreditLineKind Kind, int Index, decimal Amount);

/// <summary>
/// An invoice as far as crediting goes: the net of each hire line and each charge, its tax rate,
/// and the net earlier credit notes took from each line, in the same order.
/// </summary>
public sealed record CreditInput(
    decimal TaxRate,
    IReadOnlyList<decimal> HireNets,
    IReadOnlyList<decimal> ChargeNets,
    IReadOnlyList<decimal> HireCredited,
    IReadOnlyList<decimal> ChargeCredited);

/// <summary>Why a line cannot be credited; <c>Position</c> is the request's place in the list.</summary>
public sealed record CreditProblem(int Position, string Message);

/// <summary>What a credit note takes back.</summary>
public sealed record CreditFigures(decimal HireNet, decimal HireTax, decimal ChargesNet, decimal ChargesTax)
{
    public decimal Total => HireNet + HireTax + ChargesNet + ChargesTax;
}

/// <summary>
/// The rules of a credit note (M21). Pure: no database, no clock. The tax follows the way the
/// invoice's was worked out: once on the hire as a whole, once on each charge. Each time it is the
/// tax of everything credited including this, less the tax of what was credited before, so
/// crediting an invoice in any number of parts gives back exactly its tax.
/// </summary>
public static class CreditNoteCalculator
{
    public static (CreditFigures? Figures, IReadOnlyList<CreditProblem> Problems) Calculate(
        CreditInput input, IReadOnlyList<CreditRequest> requests)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(requests);
        var problems = new List<CreditProblem>();
        var seen = new HashSet<(CreditLineKind, int)>();
        var hire = 0m;
        var chargesNet = 0m;
        var chargesTax = 0m;
        for (var i = 0; i < requests.Count; i++)
        {
            var request = requests[i];
            var nets = request.Kind == CreditLineKind.Hire ? input.HireNets : input.ChargeNets;
            var credited = request.Kind == CreditLineKind.Hire ? input.HireCredited : input.ChargeCredited;
            if (request.Index < 0 || request.Index >= nets.Count)
            {
                problems.Add(new CreditProblem(i, "The invoice has no such line."));
                continue;
            }

            if (!seen.Add((request.Kind, request.Index)))
            {
                problems.Add(new CreditProblem(i, "Name each line once."));
                continue;
            }

            var left = nets[request.Index] - credited[request.Index];
            if (request.Amount <= 0m || decimal.Round(request.Amount, 2) != request.Amount)
            {
                problems.Add(new CreditProblem(i, "Credit more than 0, with at most two decimal places."));
            }
            else if (request.Amount > left)
            {
                problems.Add(new CreditProblem(i, left == 0m
                    ? "This line has been credited in full."
                    : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"The most that can be credited is {left:0.00}.")));
            }
            else if (request.Kind == CreditLineKind.Hire)
            {
                hire += request.Amount;
            }
            else
            {
                var before = credited[request.Index];
                chargesNet += request.Amount;
                chargesTax += SettlementCalculator.TaxOf(before + request.Amount, input.TaxRate) - SettlementCalculator.TaxOf(before, input.TaxRate);
            }
        }

        if (problems.Count > 0)
        {
            return (null, problems);
        }

        var hireBefore = input.HireCredited.Sum();
        var hireTax = SettlementCalculator.TaxOf(hireBefore + hire, input.TaxRate) - SettlementCalculator.TaxOf(hireBefore, input.TaxRate);
        return (new CreditFigures(hire, hireTax, chargesNet, chargesTax), problems);
    }
}

/// <summary>Credit note numbers: the region's code, <c>CN</c> and six digits, such as <c>NTH-CN-000007</c>.</summary>
public static class CreditNoteNumber
{
    public static string For(string regionCode, int sequence)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(regionCode);
        ArgumentOutOfRangeException.ThrowIfLessThan(sequence, 1);
        return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{regionCode}-CN-{sequence:D6}");
    }
}
