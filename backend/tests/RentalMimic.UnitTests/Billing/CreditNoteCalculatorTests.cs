using FsCheck;
using FsCheck.Fluent;
using RentalMimic.Api.Modules.Billing;

namespace RentalMimic.UnitTests.Billing;

/// <summary>The design's M21 rules: no line beyond its net, and parts that add up to the invoice.</summary>
public sealed class CreditNoteCalculatorTests
{
    private static readonly Config Runs = Config.QuickThrowOnFailure.WithMaxTest(1000);

    private static CreditInput Input(decimal[] hire, decimal[] charges, decimal rate = 0.15m, decimal[]? hireCredited = null, decimal[]? chargeCredited = null) =>
        new(rate, hire, charges, hireCredited ?? new decimal[hire.Length], chargeCredited ?? new decimal[charges.Length]);

    [Fact]
    public void Crediting_everything_at_once_gives_the_invoice_figures()
    {
        var (figures, problems) = CreditNoteCalculator.Calculate(
            Input([540m], [100m]),
            [new(CreditLineKind.Hire, 0, 540m), new(CreditLineKind.Charge, 0, 100m)]);

        Assert.Empty(problems);
        Assert.Equal((540m, 81m, 100m, 15m, 736m), (figures!.HireNet, figures.HireTax, figures.ChargesNet, figures.ChargesTax, figures.Total));
    }

    [Fact]
    public void The_cents_of_a_split_credit_add_up_to_the_tax_of_the_whole()
    {
        // 15 % of 0.10 is 0.015, which rounds up to 0.02; two halves of 0.05 rounded alone would give 0.02 too many.
        var first = CreditNoteCalculator.Calculate(Input([0.10m], []), [new(CreditLineKind.Hire, 0, 0.05m)]).Figures!;
        var second = CreditNoteCalculator.Calculate(Input([0.10m], [], hireCredited: [0.05m]), [new(CreditLineKind.Hire, 0, 0.05m)]).Figures!;

        Assert.Equal(0.02m, first.HireTax + second.HireTax);
    }

    [Theory]
    [InlineData(CreditLineKind.Hire, 1, "1")]
    [InlineData(CreditLineKind.Charge, 0, "1")]
    [InlineData(CreditLineKind.Hire, -1, "1")]
    [InlineData(CreditLineKind.Hire, 0, "0")]
    [InlineData(CreditLineKind.Hire, 0, "-1")]
    [InlineData(CreditLineKind.Hire, 0, "1.005")]
    [InlineData(CreditLineKind.Hire, 0, "60.01")]
    public void A_line_that_is_not_there_or_asks_too_much_is_refused(CreditLineKind kind, int index, string amount)
    {
        var (figures, problems) = CreditNoteCalculator.Calculate(
            Input([100m], [], hireCredited: [40m]),
            [new(kind, index, decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture))]);

        Assert.Null(figures);
        Assert.Equal(0, Assert.Single(problems).Position);
    }

    [Fact]
    public void A_line_named_twice_is_refused()
    {
        var (figures, problems) = CreditNoteCalculator.Calculate(
            Input([100m], []), [new(CreditLineKind.Hire, 0, 1m), new(CreditLineKind.Hire, 0, 1m)]);

        Assert.Null(figures);
        Assert.Equal(1, Assert.Single(problems).Position);
    }

    [Fact]
    public void Crediting_an_invoice_in_any_parts_gives_back_exactly_its_tax_and_total()
    {
        var cents = Gen.Choose(1, 100_000).Select(c => c / 100m);
        var invoices = from rate in Gen.Elements(0.15m, 0.10m, 0m, 0.125m)
                       from hire in Gen.ArrayOf(cents, 3)
                       from charges in Gen.ArrayOf(cents, 2)
                       from shares in Gen.ArrayOf(Gen.Choose(0, 100), 40)
                       select (rate, hire, charges, shares);

        Check.One(Runs, Prop.ForAll(invoices.ToArbitrary(), x =>
        {
            var hireCredited = new decimal[x.hire.Length];
            var chargeCredited = new decimal[x.charges.Length];
            var (net, tax, share) = (0m, 0m, 0);

            bool Issue(List<CreditRequest> requests)
            {
                if (requests.Count == 0)
                {
                    return true;
                }

                var (figures, _) = CreditNoteCalculator.Calculate(
                    Input(x.hire, x.charges, x.rate, [.. hireCredited], [.. chargeCredited]), requests);
                if (figures is null || figures.HireTax < 0 || figures.ChargesTax < 0)
                {
                    return false;
                }

                net += figures.HireNet + figures.ChargesNet;
                tax += figures.HireTax + figures.ChargesTax;
                foreach (var request in requests)
                {
                    (request.Kind == CreditLineKind.Hire ? hireCredited : chargeCredited)[request.Index] += request.Amount;
                }

                return true;
            }

            var lines = x.hire.Select((amount, i) => (Kind: CreditLineKind.Hire, Index: i, amount))
                .Concat(x.charges.Select((amount, i) => (Kind: CreditLineKind.Charge, Index: i, amount))).ToList();

            // A few partial notes, then one for what is left.
            for (var round = 0; round < 6; round++)
            {
                var requests = new List<CreditRequest>();
                foreach (var line in lines)
                {
                    var left = line.amount - (line.Kind == CreditLineKind.Hire ? hireCredited : chargeCredited)[line.Index];
                    var part = Math.Floor(left * x.shares[share++ % x.shares.Length]) / 100m;
                    if (part > 0m)
                    {
                        requests.Add(new CreditRequest(line.Kind, line.Index, part));
                    }
                }

                if (!Issue(requests))
                {
                    return false;
                }
            }

            var rest = lines
                .Select(l => new CreditRequest(l.Kind, l.Index, l.amount - (l.Kind == CreditLineKind.Hire ? hireCredited : chargeCredited)[l.Index]))
                .Where(r => r.Amount > 0m).ToList();
            var expectedTax = SettlementCalculator.TaxOf(x.hire.Sum(), x.rate) + x.charges.Sum(c => SettlementCalculator.TaxOf(c, x.rate));
            return Issue(rest) && net == x.hire.Sum() + x.charges.Sum() && tax == expectedTax;
        }));
    }

    [Fact]
    public void A_number_is_the_region_CN_and_six_digits() => Assert.Equal("NTH-CN-000007", CreditNoteNumber.For("NTH", 7));
}
