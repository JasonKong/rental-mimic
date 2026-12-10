using FsCheck;
using FsCheck.Fluent;
using RentalMimic.Api.Modules.Shop;

namespace RentalMimic.UnitTests.Shop;

/// <summary>The design's M18 alternatives: only what was offered and is free, nearest first, at most five.</summary>
public sealed class AlternativeFinderTests
{
    private static readonly string[] Names = ["Auckland", "Dunedin", "Hamilton", "Sydney"];

    private static Gen<AlternativeCandidate> Candidate =>
        Gen.Choose(0, Names.Length - 1).SelectMany(n => Gen.Choose(-7, 7).SelectMany(shift => Gen.Elements(
            PublicAvailabilityBand.Available, PublicAvailabilityBand.Few, PublicAvailabilityBand.None)
            .Select(band => new AlternativeCandidate(Names[n].ToLowerInvariant(), Names[n], shift, band))));

    private static Gen<List<AlternativeCandidate>> Candidates =>
        Gen.ListOf(Candidate).Select(list => list.DistinctBy(c => (c.Branch, c.ShiftDays)).ToList());

    private static void Check(Func<List<AlternativeCandidate>, bool> property) =>
        Prop.ForAll(Candidates.ToArbitrary(), candidates => property(candidates)).Check(Config.QuickThrowOnFailure.WithMaxTest(500));

    [Fact]
    public void Only_candidates_that_were_offered_and_are_free_come_back_and_never_more_than_five()
    {
        Check(candidates =>
        {
            var chosen = AlternativeFinder.Choose(candidates);
            return chosen.All(c => candidates.Contains(c) && c.Band != PublicAvailabilityBand.None) && chosen.Count <= AlternativeFinder.MaxOffered;
        });
    }

    [Fact]
    public void They_come_nearest_first_then_by_branch_name_and_the_order_does_not_depend_on_the_input_order()
    {
        Check(candidates =>
        {
            var chosen = AlternativeFinder.Choose(candidates);
            var distances = chosen.Select(c => Math.Abs(c.ShiftDays)).ToList();
            var reversed = AlternativeFinder.Choose(Enumerable.Reverse(candidates));
            return distances.SequenceEqual(distances.Order()) && chosen.SequenceEqual(reversed);
        });
    }

    [Fact]
    public void A_free_candidate_is_never_passed_over_for_a_farther_one()
    {
        Check(candidates =>
        {
            var chosen = AlternativeFinder.Choose(candidates);
            var free = candidates.Where(c => c.Band != PublicAvailabilityBand.None).ToList();
            if (chosen.Count == 0)
            {
                return free.Count == 0;
            }

            var farthest = chosen.Max(c => Math.Abs(c.ShiftDays));
            return free.Where(c => !chosen.Contains(c)).All(c => Math.Abs(c.ShiftDays) >= farthest);
        });
    }

    [Fact]
    public void With_nothing_free_nothing_is_offered()
    {
        var none = new[]
        {
            new AlternativeCandidate("auckland", "Auckland", 1, PublicAvailabilityBand.None),
            new AlternativeCandidate("dunedin", "Dunedin", 0, PublicAvailabilityBand.None),
        };

        Assert.Empty(AlternativeFinder.Choose(none));
        Assert.Empty(AlternativeFinder.Choose([]));
    }

    [Fact]
    public void Other_branches_on_the_same_dates_come_before_a_move_of_days_and_the_earlier_day_before_the_later()
    {
        var chosen = AlternativeFinder.Choose(
        [
            new AlternativeCandidate("auckland", "Auckland", 2, PublicAvailabilityBand.Few),
            new AlternativeCandidate("auckland", "Auckland", -2, PublicAvailabilityBand.Available),
            new AlternativeCandidate("hamilton", "Hamilton", 0, PublicAvailabilityBand.Few),
            new AlternativeCandidate("dunedin", "Dunedin", 0, PublicAvailabilityBand.Available),
        ]);

        Assert.Equal([("dunedin", 0), ("hamilton", 0), ("auckland", -2), ("auckland", 2)], chosen.Select(c => (c.Branch, c.ShiftDays)));
    }
}
