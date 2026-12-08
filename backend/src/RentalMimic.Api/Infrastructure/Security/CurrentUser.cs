using System.Globalization;
using System.Security.Claims;

namespace RentalMimic.Api.Infrastructure.Security;

/// <summary>The signed-in user, as far as code outside the HTTP layer needs to know.</summary>
public interface ICurrentUser
{
    int? UserId { get; }
}

/// <summary>
/// The request's signed-in user. A background job that acts for a login, as the deposit job
/// cancels an unpaid order as the customer who placed it (M14), says so with <see cref="ActFor"/>
/// in its own scope.
/// </summary>
public sealed class HttpCurrentUser(IHttpContextAccessor accessor) : ICurrentUser
{
    private int? _actingFor;

    public int? UserId => _actingFor ?? SignedIn;

    /// <summary>Makes <see cref="UserId"/> this login for the rest of the scope.</summary>
    public void ActFor(int userId) => _actingFor = userId;

    private int? SignedIn =>
        int.TryParse(
            accessor.HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier),
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out var id)
            ? id
            : null;
}
