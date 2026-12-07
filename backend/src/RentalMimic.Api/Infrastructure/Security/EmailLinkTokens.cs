using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;

namespace RentalMimic.Api.Infrastructure.Security;

/// <summary>
/// The tokens in the links of the account emails (M12): the time they were made, the login's id,
/// what they are for and its security stamp, signed by data protection, whose keys are in the
/// database. Like Identity's own provider, but on the app's clock, so a link's life can be tested,
/// and in base64url, so a token goes into a link as it is.
/// <para>A token stops working when it expires, and when the login's security stamp changes: confirming the
/// email, resetting the password, closing or locking the account all renew it.</para>
/// </summary>
public abstract class EmailLinkTokenProvider(IDataProtectionProvider protection, TimeProvider time, string name, TimeSpan lifespan)
    : IUserTwoFactorTokenProvider<AppUser>
{
    private readonly IDataProtector _protector = protection.CreateProtector("RentalMimic.EmailLinkTokens", name);

    public TimeSpan Lifespan => lifespan;

    /// <summary>These tokens go in emails' links, never into a second sign-in step.</summary>
    public Task<bool> CanGenerateTwoFactorTokenAsync(UserManager<AppUser> manager, AppUser user) => Task.FromResult(false);

    public async Task<string> GenerateAsync(string purpose, UserManager<AppUser> manager, AppUser user)
    {
        using var stream = new MemoryStream();
        await using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(time.GetUtcNow().UtcTicks);
            writer.Write(user.Id);
            writer.Write(purpose);
            writer.Write(await manager.GetSecurityStampAsync(user));
        }

        return WebEncoders.Base64UrlEncode(_protector.Protect(stream.ToArray()));
    }

    public async Task<bool> ValidateAsync(string purpose, string token, UserManager<AppUser> manager, AppUser user)
    {
        byte[] payload;
        try
        {
            payload = _protector.Unprotect(WebEncoders.Base64UrlDecode(token));
        }
        catch (Exception exception) when (exception is FormatException or CryptographicException)
        {
            return false;
        }

        try
        {
            using var reader = new BinaryReader(new MemoryStream(payload), Encoding.UTF8);
            var made = new DateTimeOffset(reader.ReadInt64(), TimeSpan.Zero);
            var userId = reader.ReadInt32();
            var madeFor = reader.ReadString();
            var stamp = reader.ReadString();
            return reader.PeekChar() == -1
                && made + lifespan >= time.GetUtcNow()
                && userId == user.Id
                && madeFor == purpose
                && stamp == await manager.GetSecurityStampAsync(user);
        }
        catch (EndOfStreamException)
        {
            return false;
        }
    }
}

/// <summary>Email confirmation links: 3 days.</summary>
public sealed class ConfirmEmailTokenProvider(IDataProtectionProvider protection, TimeProvider time)
    : EmailLinkTokenProvider(protection, time, Name, TimeSpan.FromDays(3))
{
    public const string Name = "ConfirmEmail";
}

/// <summary>Password reset links: 1 hour.</summary>
public sealed class ResetPasswordTokenProvider(IDataProtectionProvider protection, TimeProvider time)
    : EmailLinkTokenProvider(protection, time, Name, TimeSpan.FromHours(1))
{
    public const string Name = "ResetPassword";
}
