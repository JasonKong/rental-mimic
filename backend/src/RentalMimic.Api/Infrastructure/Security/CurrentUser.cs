using System.Globalization;
using System.Security.Claims;

namespace RentalMimic.Api.Infrastructure.Security;

/// <summary>The signed-in user, as far as code outside the HTTP layer needs to know.</summary>
public interface ICurrentUser
{
    int? UserId { get; }
}

public sealed class HttpCurrentUser(IHttpContextAccessor accessor) : ICurrentUser
{
    public int? UserId =>
        int.TryParse(
            accessor.HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier),
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out var id)
            ? id
            : null;
}
