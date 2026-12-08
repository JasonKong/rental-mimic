using System.Text;
using RentalMimic.Api.Modules.Payments;

namespace RentalMimic.UnitTests.Payments;

/// <summary>The design's M14 webhook signature: a good one, a wrong secret, an old timestamp, a changed body.</summary>
public sealed class StripeSignatureTests
{
    private const string Secret = "whsec_test_unit_secret_0123456789";
    private static readonly DateTimeOffset Now = new(2027, 3, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly byte[] Body = Encoding.UTF8.GetBytes("""{"id":"evt_1","type":"checkout.session.completed"}""");

    [Fact]
    public void A_body_signed_with_the_secret_now_is_valid()
    {
        Assert.True(StripeSignature.IsValid(Body, StripeSignature.Header(Body, Secret, Now), Secret, Now));
    }

    [Fact]
    public void The_header_is_stripes_t_and_v1_scheme()
    {
        // Stripe's documented scheme: v1 is the hex HMAC-SHA256 of "{t}.{body}" keyed with the secret.
        var expected = Convert.ToHexStringLower(System.Security.Cryptography.HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(Secret), Encoding.UTF8.GetBytes($"{Now.ToUnixTimeSeconds()}.").Concat(Body).ToArray()));

        Assert.Equal($"t={Now.ToUnixTimeSeconds()},v1={expected}", StripeSignature.Header(Body, Secret, Now));
    }

    [Theory]
    [InlineData(-5 * 60)]
    [InlineData(5 * 60)]
    public void A_timestamp_up_to_five_minutes_either_side_is_valid(int seconds)
    {
        Assert.True(StripeSignature.IsValid(Body, StripeSignature.Header(Body, Secret, Now.AddSeconds(seconds)), Secret, Now));
    }

    [Theory]
    [InlineData(-5 * 60 - 1)]
    [InlineData(5 * 60 + 1)]
    public void A_timestamp_further_away_is_not(int seconds)
    {
        Assert.False(StripeSignature.IsValid(Body, StripeSignature.Header(Body, Secret, Now.AddSeconds(seconds)), Secret, Now));
    }

    [Fact]
    public void A_wrong_secret_or_a_changed_body_is_not_valid()
    {
        var header = StripeSignature.Header(Body, Secret, Now);

        Assert.False(StripeSignature.IsValid(Body, header, "whsec_test_another_secret_98765", Now));
        Assert.False(StripeSignature.IsValid(Encoding.UTF8.GetBytes("""{"id":"evt_1","type":"charge.refunded"}"""), header, Secret, Now));
    }

    [Fact]
    public void Any_one_of_several_v1_signatures_may_match_as_while_stripe_rolls_a_secret()
    {
        var good = StripeSignature.Header(Body, Secret, Now);
        var other = StripeSignature.Header(Body, "whsec_test_the_old_secret_00000", Now).Split(',')[1];

        Assert.True(StripeSignature.IsValid(Body, $"{good.Split(',')[0]},{other},{good.Split(',')[1]}", Secret, Now));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("v1=abc")]
    [InlineData("t=1803632400")]
    [InlineData("t=soon,v1=0000000000000000000000000000000000000000000000000000000000000000")]
    [InlineData("t=99999999999999999999,v1=0000000000000000000000000000000000000000000000000000000000000000")]
    [InlineData("t=1803632400,v1=zz00000000000000000000000000000000000000000000000000000000000000")]
    [InlineData("t=1803632400,v0=0000000000000000000000000000000000000000000000000000000000000000")]
    public void A_missing_or_malformed_header_is_not_valid(string? header)
    {
        Assert.False(StripeSignature.IsValid(Body, header, Secret, Now));
    }

    [Fact]
    public void An_empty_secret_never_validates()
    {
        Assert.False(StripeSignature.IsValid(Body, StripeSignature.Header(Body, string.Empty, Now), string.Empty, Now));
    }
}
