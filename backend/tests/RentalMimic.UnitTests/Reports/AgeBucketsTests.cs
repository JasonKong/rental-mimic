using FsCheck;
using FsCheck.Fluent;
using RentalMimic.Api.Modules.Reports;

namespace RentalMimic.UnitTests.Reports;

/// <summary>The design's M17 age buckets: 0 to 7, 8 to 30, 31 to 60 and over 60 days.</summary>
public sealed class AgeBucketsTests
{
    [Theory]
    [InlineData(0, AgeBucket.Days0To7)]
    [InlineData(7, AgeBucket.Days0To7)]
    [InlineData(8, AgeBucket.Days8To30)]
    [InlineData(30, AgeBucket.Days8To30)]
    [InlineData(31, AgeBucket.Days31To60)]
    [InlineData(60, AgeBucket.Days31To60)]
    [InlineData(61, AgeBucket.Over60)]
    public void The_edges_fall_where_the_design_puts_them(int days, AgeBucket expected) =>
        Assert.Equal(expected, AgeBuckets.Of(days));

    [Fact]
    public void An_older_debt_is_never_in_an_earlier_bucket()
    {
        var gen = Gen.Choose(0, 400).SelectMany(a => Gen.Choose(0, 400).Select(b => (a, b)));

        Prop.ForAll(gen.ToArbitrary(), pair => pair.a > pair.b ? AgeBuckets.Of(pair.a) >= AgeBuckets.Of(pair.b) : AgeBuckets.Of(pair.a) <= AgeBuckets.Of(pair.b))
            .Check(Config.QuickThrowOnFailure.WithMaxTest(1000));
    }
}
