using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Modules.Branches;

namespace RentalMimic.Api.Modules.LiveBoard;

/// <summary>What the board hub sends to a browser.</summary>
public interface IBoardClient
{
    /// <summary>Something on the branch's board changed: the board reads itself again.</summary>
    Task BoardChanged(int branchId);
}

/// <summary>
/// The live branch board (M10). A browser joins the boards it shows and hears which branch's board
/// changed, never what changed: the board reads itself again through the API, which checks that
/// request as it checks any other.
/// </summary>
[Authorize]
public sealed class BoardHub(
    AppDbContext db,
    SignInManager<AppUser> signIn,
    IAuthorizationService authorization,
    BoardWatchers watchers) : Hub<IBoardClient>
{
    public const string Path = "/api/hubs/board";

    public static string GroupName(int branchId) => string.Create(CultureInfo.InvariantCulture, $"board-{branchId}");

    public override Task OnConnectedAsync()
    {
        watchers.Connected();
        return base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        watchers.Disconnected();
        return base.OnDisconnectedAsync(exception);
    }

    /// <summary>
    /// Joins a branch's board, for people who may read it (<c>work-at-branch</c>). A connection keeps
    /// the claims it opened with, so each join reads the user again: a disabled user, or one whose
    /// sessions ended, is refused and disconnected, and a user whose branch or region changed is
    /// checked against the new one.
    /// </summary>
    public async Task JoinBoard(int branchId)
    {
        var user = await signIn.ValidateSecurityStampAsync(Context.User);
        if (user is null)
        {
            Context.Abort();
            throw new HubException("Your session has ended. Sign in again.");
        }

        var branch = await db.Branches()
            .Where(b => b.Id == branchId)
            .Select(b => new BranchRef(b.Id, b.RegionId))
            .FirstOrDefaultAsync(Context.ConnectionAborted)
            ?? throw new HubException("There is no such branch.");
        var principal = await signIn.CreateUserPrincipalAsync(user);
        if (!await authorization.IsAllowedAsync(principal, branch, Policies.WorkAtBranch))
        {
            throw new HubException("Only people who work at this branch can see its board.");
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, GroupName(branchId), Context.ConnectionAborted);
    }

    public Task LeaveBoard(int branchId) =>
        Groups.RemoveFromGroupAsync(Context.ConnectionId, GroupName(branchId), Context.ConnectionAborted);
}

/// <summary>
/// How many browsers are connected to the board hub on this server. With none, nothing works out
/// which boards a change touched: the seed commands and the tests that do not listen pay nothing.
/// </summary>
public sealed class BoardWatchers
{
    private int _connections;

    public bool Any => Volatile.Read(ref _connections) > 0;

    public void Connected() => Interlocked.Increment(ref _connections);

    public void Disconnected() => Interlocked.Decrement(ref _connections);
}
