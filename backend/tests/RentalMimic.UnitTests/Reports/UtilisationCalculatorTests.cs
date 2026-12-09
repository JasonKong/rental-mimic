using FsCheck;
using FsCheck.Fluent;
using RentalMimic.Api.Modules.Reports;

namespace RentalMimic.UnitTests.Reports;

/// <summary>The design's M17 utilisation: time available and time hired over a period, clipped and counted once.</summary>
public sealed class UtilisationCalculatorTests
{
    private static readonly Config Runs = Config.QuickThrowOnFailure.WithMaxTest(1000);
    private static readonly DateTimeOffset Origin = new(2027, 1, 1, 0, 0, 0, TimeSpan.FromHours(13));
    private static readonly Span Year = new(Origin, Origin.AddHours(24 * 100));

    private static DateTimeOffset At(int hours) => Origin.AddHours(hours);

    /// <summary>A span that may reach before and after the 100-day period.</summary>
    private static Gen<Span> SpanGen() =>
        Gen.Choose(-500, 2900).SelectMany(start => Gen.Choose(0, 400).Select(length => new Span(At(start), At(start + length))));

    private static Gen<UnitTime> UnitGen() =>
        Gen.Choose(1, 3).SelectMany(product =>
            Gen.ListOf(SpanGen()).SelectMany(available =>
                Gen.ListOf(SpanGen()).Select(hired => new UnitTime(product, [.. available], [.. hired]))));

    private static Gen<List<UnitTime>> UnitsGen() => Gen.ListOf(UnitGen()).Select(l => l.ToList());

    [Fact]
    public void A_unit_hired_for_part_of_the_time_it_was_available_adds_up()
    {
        var unit = new UnitTime(1, [new Span(At(0), At(240))], [new Span(At(48), At(96))]);

        var product = Assert.Single(UtilisationCalculator.Calculate(Year, [unit]));

        Assert.Equal((1, TimeSpan.FromHours(240), TimeSpan.FromHours(48)), (product.Units, product.Available, product.Hired));
        Assert.Equal(10m, UtilisationCalculator.Days(product.Available));
        Assert.Equal(0.2m, UtilisationCalculator.Ratio(product.Available, product.Hired));
    }

    [Fact]
    public void A_booking_from_before_the_period_counts_only_its_days_inside_it()
    {
        var period = new Span(At(240), At(480));
        var unit = new UnitTime(1, [new Span(At(0), At(480))], [new Span(At(200), At(264))]);

        Assert.Equal(TimeSpan.FromHours(24), Assert.Single(UtilisationCalculator.Calculate(period, [unit])).Hired);
    }

    [Fact]
    public void Hire_while_the_unit_was_not_available_is_not_counted()
    {
        var unit = new UnitTime(1, [new Span(At(0), At(100))], [new Span(At(50), At(300))]);

        Assert.Equal(TimeSpan.FromHours(50), Assert.Single(UtilisationCalculator.Calculate(Year, [unit])).Hired);
    }

    [Fact]
    public void Nothing_available_has_no_ratio()
    {
        Assert.Null(UtilisationCalculator.Ratio(TimeSpan.Zero, TimeSpan.Zero));
    }

    [Fact]
    public void A_unit_that_was_out_of_service_for_a_block_loses_that_time()
    {
        var left = UtilisationCalculator.Subtract([new Span(At(0), At(100))], [new Span(At(20), At(30)), new Span(At(90), At(120))]);

        Assert.Equal([new Span(At(0), At(20)), new Span(At(30), At(90))], left);
    }

    [Fact]
    public void Hired_never_exceeds_available()
    {
        Prop.ForAll(UnitsGen().ToArbitrary(), units =>
            UtilisationCalculator.Calculate(Year, units).All(p => p.Hired <= p.Available)).Check(Runs);
    }

    [Fact]
    public void Available_is_never_more_than_the_period_for_each_unit()
    {
        Prop.ForAll(UnitsGen().ToArbitrary(), units =>
            UtilisationCalculator.Calculate(Year, units).All(p => p.Available <= p.Units * Year.Length)).Check(Runs);
    }

    [Fact]
    public void The_two_halves_of_a_period_add_up_to_the_whole()
    {
        var gen = UnitsGen().SelectMany(units => Gen.Choose(1, 2399).Select(cut => (units, cut)));

        Prop.ForAll(gen.ToArbitrary(), pair =>
        {
            var (units, cut) = pair;
            var whole = UtilisationCalculator.Calculate(Year, units).ToDictionary(p => p.ProductId);
            var first = UtilisationCalculator.Calculate(new Span(Year.Start, At(cut)), units).ToDictionary(p => p.ProductId);
            var second = UtilisationCalculator.Calculate(new Span(At(cut), Year.End), units).ToDictionary(p => p.ProductId);
            return whole.All(w =>
                w.Value.Available == first[w.Key].Available + second[w.Key].Available
                && w.Value.Hired == first[w.Key].Hired + second[w.Key].Hired);
        }).Check(Runs);
    }

    [Fact]
    public void A_booking_outside_the_period_counts_for_nothing()
    {
        var gen = UnitGen().SelectMany(unit => Gen.Choose(0, 300).SelectMany(length =>
            Gen.Choose(0, 1000).Select(before => (unit, extra: new Span(At(-1000 - length - before), At(-1000 - before))))));

        Prop.ForAll(gen.ToArbitrary(), pair =>
        {
            var (unit, extra) = pair;
            var with = unit with { Hired = [.. unit.Hired, extra] };
            return UtilisationCalculator.Calculate(Year, [unit]).SequenceEqual(UtilisationCalculator.Calculate(Year, [with]));
        }).Check(Runs);
    }

    [Fact]
    public void Overlapping_bookings_of_one_unit_count_once()
    {
        var gen = UnitGen();

        Prop.ForAll(gen.ToArbitrary(), unit =>
        {
            var doubled = unit with { Hired = [.. unit.Hired, .. unit.Hired], Available = [.. unit.Available, .. unit.Available] };
            return UtilisationCalculator.Calculate(Year, [unit]).SequenceEqual(UtilisationCalculator.Calculate(Year, [doubled]));
        }).Check(Runs);
    }

    [Fact]
    public void An_empty_period_gives_nothing()
    {
        Prop.ForAll(UnitsGen().ToArbitrary(), units =>
            UtilisationCalculator.Calculate(new Span(At(50), At(50)), units).All(p => p.Available == TimeSpan.Zero && p.Hired == TimeSpan.Zero)).Check(Runs);
    }

    [Fact]
    public void Units_are_counted_for_each_product()
    {
        var units = new[] { new UnitTime(2, [], []), new UnitTime(1, [], []), new UnitTime(2, [], []) };

        Assert.Equal([(1, 1), (2, 2)], UtilisationCalculator.Calculate(Year, units).Select(p => (p.ProductId, p.Units)));
    }
}
