using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.IntegrationTests.Infrastructure;

namespace RentalMimic.IntegrationTests.Auth;

/// <summary>
/// The tokens in the account emails' links (M12): they last 3 days for a confirmation and 1 hour
/// for a reset, by the app's clock, and stop working when the login's security stamp changes.
/// </summary>
public sealed class EmailLinkTokenTests(ApiFactory api) : ApiTest(api)
{
    private const string Purpose = UserManager<AppUser>.ConfirmEmailTokenPurpose;

    [Theory]
    [InlineData(ConfirmEmailTokenProvider.Name, 3 * 24 * 60)]
    [InlineData(ResetPasswordTokenProvider.Name, 60)]
    public async Task A_token_works_until_its_life_is_over(string provider, int minutes)
    {
        var login = await Api.CreateCustomerLoginAsync("ana@example.test");
        await using var scope = Api.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var user = (await users.FindByIdAsync(login.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)))!;
        var token = await users.GenerateUserTokenAsync(user, provider, Purpose);

        Api.Time.Advance(TimeSpan.FromMinutes(minutes));
        Assert.True(await users.VerifyUserTokenAsync(user, provider, Purpose, token));

        Api.Time.Advance(TimeSpan.FromSeconds(1));
        Assert.False(await users.VerifyUserTokenAsync(user, provider, Purpose, token));
    }

    [Fact]
    public async Task A_token_is_for_one_login_one_purpose_and_one_security_stamp()
    {
        var login = await Api.CreateCustomerLoginAsync("ana@example.test");
        var other = await Api.CreateCustomerLoginAsync("mere@example.test");
        await using var scope = Api.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var user = (await users.FindByEmailAsync(login.Email!))!;
        var someoneElse = (await users.FindByEmailAsync(other.Email!))!;
        var token = await users.GenerateUserTokenAsync(user, ConfirmEmailTokenProvider.Name, Purpose);

        Assert.True(await users.VerifyUserTokenAsync(user, ConfirmEmailTokenProvider.Name, Purpose, token));
        Assert.False(await users.VerifyUserTokenAsync(someoneElse, ConfirmEmailTokenProvider.Name, Purpose, token));
        Assert.False(await users.VerifyUserTokenAsync(user, ConfirmEmailTokenProvider.Name, "ResetPassword", token));
        // Each provider has keys of its own.
        Assert.False(await users.VerifyUserTokenAsync(user, ResetPasswordTokenProvider.Name, Purpose, token));
        Assert.False(await users.VerifyUserTokenAsync(user, ConfirmEmailTokenProvider.Name, Purpose, token[..^2]));
        Assert.False(await users.VerifyUserTokenAsync(user, ConfirmEmailTokenProvider.Name, Purpose, "not a token"));

        await users.UpdateSecurityStampAsync(user);
        Assert.False(await users.VerifyUserTokenAsync(user, ConfirmEmailTokenProvider.Name, Purpose, token));
    }

    [Fact]
    public async Task A_token_fits_in_a_link_as_it_is()
    {
        var login = await Api.CreateCustomerLoginAsync("ana@example.test");
        await using var scope = Api.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();

        var token = await users.GenerateEmailConfirmationTokenAsync((await users.FindByEmailAsync(login.Email!))!);

        Assert.Matches("^[A-Za-z0-9_-]+$", token);
    }
}
