using RentalMimic.Api.Infrastructure;

namespace RentalMimic.UnitTests.Infrastructure;

/// <summary>The design's M11 slug rules: lower-case letters and digits with single hyphens between them, at most 60.</summary>
public sealed class SlugsTests
{
    private static readonly string Sixty = string.Concat(Enumerable.Repeat("abcdefghij", 6));

    [Theory]
    [InlineData("excavators")]
    [InlineData("mini-excavators")]
    [InlineData("1-7-t-mini-excavator")]
    [InlineData("a")]
    public void A_slug_of_lower_case_letters_and_digits_with_single_hyphens_is_valid(string slug) =>
        Assert.True(Slugs.IsValid(slug));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Excavators")]
    [InlineData("mini excavators")]
    [InlineData("mini--excavators")]
    [InlineData("-excavators")]
    [InlineData("excavators-")]
    [InlineData("mini_excavators")]
    [InlineData("élite")]
    public void Anything_else_is_not_valid(string? slug) =>
        Assert.False(Slugs.IsValid(slug));

    [Fact]
    public void A_slug_may_be_sixty_characters_and_no_more()
    {
        Assert.True(Slugs.IsValid(Sixty));
        Assert.False(Slugs.IsValid(Sixty + "a"));
    }

    [Theory]
    [InlineData("Mini Excavators", "mini-excavators")]
    [InlineData("1.7 t Mini Excavator", "1-7-t-mini-excavator")]
    [InlineData("  Access & Lifting!  ", "access-lifting")]
    [InlineData("Élite Café Trailer", "elite-cafe-trailer")]
    [InlineData("Wellington — Harbour", "wellington-harbour")]
    [InlineData("already-a-slug", "already-a-slug")]
    public void A_slug_from_a_name_drops_accents_lowers_letters_and_makes_each_other_run_one_hyphen(string name, string slug) =>
        Assert.Equal(slug, Slugs.From(name));

    [Theory]
    [InlineData("!!!")]
    [InlineData("")]
    [InlineData("挖掘机")]
    public void A_name_without_letters_or_digits_gives_the_fallback(string name) =>
        Assert.Equal(Slugs.Fallback, Slugs.From(name));

    [Fact]
    public void A_long_name_is_cut_at_the_last_hyphen_that_fits()
    {
        var slug = Slugs.From("Heavy Duty Ride On Concrete Floor Grinder With Dust Extraction And Spare Discs");

        Assert.Equal("heavy-duty-ride-on-concrete-floor-grinder-with-dust", slug);
    }

    [Fact]
    public void A_long_name_whose_word_ends_at_sixty_keeps_that_word()
    {
        Assert.Equal(Sixty, Slugs.From(Sixty + " more"));
    }

    [Fact]
    public void A_long_word_with_no_hyphen_is_cut_at_sixty()
    {
        Assert.Equal(Sixty, Slugs.From(Sixty + "abc"));
    }

    [Fact]
    public void A_number_goes_after_a_hyphen_and_the_slug_is_cut_first_when_both_would_not_fit()
    {
        Assert.Equal("excavators-2", Slugs.WithNumber("excavators", 2));

        var cut = Slugs.WithNumber("heavy-duty-ride-on-concrete-floor-grinder-with-dust-extract", 12);

        Assert.Equal("heavy-duty-ride-on-concrete-floor-grinder-with-dust-12", cut);
        Assert.True(Slugs.IsValid(cut));
    }

    [Fact]
    public void A_free_slug_is_the_wanted_one_or_the_first_numbered_one_not_taken()
    {
        Assert.Equal("excavators", Slugs.FirstFree(new HashSet<string>(), "excavators"));
        Assert.Equal("excavators-2", Slugs.FirstFree(new HashSet<string> { "excavators" }, "excavators"));
        Assert.Equal("excavators-4", Slugs.FirstFree(new HashSet<string> { "excavators", "excavators-2", "excavators-3" }, "excavators"));
    }
}
