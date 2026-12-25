using System.Net;
using RentalMimic.Api.Modules.Auth;
using RentalMimic.Api.Modules.Shop;
using RentalMimic.IntegrationTests.Infrastructure;
using RentalMimic.IntegrationTests.Orders;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Shop;

/// <summary>The design's M22 two-factor sign-in for customers.</summary>
public sealed class ShopTwoFactorTests(ApiFactory api) : OrderTestBase(api)
{
    private const string Buyer = "buyer@harbour.example";

    private const string TwoFactor = "/api/shop/me/two-factor";

    private async Task<HttpClient> BuyerAsync()
    {
        await Api.CreateCustomerLoginAsync(Buyer, Account.Id);
        return await Api.SignedInShopClientAsync(Buyer);
    }

    /// <summary>Turns it on, and gives the key and the recovery codes.</summary>
    private async Task<(string Key, IReadOnlyList<string> Codes)> TurnOnAsync(HttpClient client)
    {
        var key = await (await SendAsync(client, HttpMethod.Post, $"{TwoFactor}/key")).ReadOkJsonAsync<AuthenticatorKeyResponse>();
        var codes = await (await SendAsync(client, HttpMethod.Post, TwoFactor, new { code = Totp.Code(key.SharedKey) }))
            .ReadOkJsonAsync<RecoveryCodesResponse>();
        return (key.SharedKey, codes.RecoveryCodes);
    }

    private Task<HttpResponseMessage> SignInAsync(HttpClient client, string? code = null, string? recoveryCode = null) =>
        SendAsync(client, HttpMethod.Post, "/api/shop/auth/login", new { email = Buyer, password = TestUsers.Password, code, recoveryCode });

    [Fact]
    public async Task A_customer_turns_it_on_and_then_signs_in_with_the_password_and_a_code()
    {
        using var buyer = await BuyerAsync();
        var (key, codes) = await TurnOnAsync(buyer);
        using var client = Api.CreateShopClient();

        var passwordOnly = await SignInAsync(client);
        var wrong = await SignInAsync(client, Totp.WrongCode(key));
        var stillOut = await client.GetAsync("/api/shop/me", Ct);
        var right = await SignInAsync(client, Totp.Code(key));
        var status = await GetAsync<TwoFactorStatus>(client, TwoFactor);

        Assert.Equal(TwoFactorCodes.RecoveryCodeCount, codes.Count);
        await AssertProblem(passwordOnly, HttpStatusCode.Unauthorized, ShopAccountEndpoints.TwoFactorRequired);
        await AssertProblem(wrong, HttpStatusCode.Unauthorized, ShopAccountEndpoints.InvalidCode);
        Assert.Equal(HttpStatusCode.Unauthorized, stillOut.StatusCode);
        Assert.Equal(HttpStatusCode.OK, right.StatusCode);
        Assert.True(status.Enabled);
    }

    [Fact]
    public async Task A_recovery_code_works_once()
    {
        using var buyer = await BuyerAsync();
        var (_, codes) = await TurnOnAsync(buyer);
        using var client = Api.CreateShopClient();

        var first = await SignInAsync(client, recoveryCode: codes[0]);
        var again = await SignInAsync(client, recoveryCode: codes[0]);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        await AssertProblem(again, HttpStatusCode.Unauthorized, ShopAccountEndpoints.InvalidCode);
    }

    [Fact]
    public async Task Turning_it_off_takes_a_code_and_the_password_is_then_enough()
    {
        using var buyer = await BuyerAsync();
        var (key, _) = await TurnOnAsync(buyer);

        var refused = await SendAsync(buyer, HttpMethod.Delete, TwoFactor, new { code = Totp.WrongCode(key) });
        var off = await SendAsync(buyer, HttpMethod.Delete, TwoFactor, new { code = Totp.Code(key) });
        using var client = Api.CreateShopClient();
        var signedIn = await SignInAsync(client);

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, off.StatusCode);
        Assert.Equal(HttpStatusCode.OK, signedIn.StatusCode);
    }

    [Fact]
    public async Task A_visitor_and_a_member_of_staff_cannot_reach_it()
    {
        using var visitor = CreateClient();
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);

        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.GetAsync(TwoFactor, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await staff.GetAsync(TwoFactor, Ct)).StatusCode);
    }
}
