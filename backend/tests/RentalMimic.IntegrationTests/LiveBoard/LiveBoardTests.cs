using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.IntegrationTests.Infrastructure;
using RentalMimic.IntegrationTests.Transfers;

namespace RentalMimic.IntegrationTests.LiveBoard;

/// <summary>
/// The live branch board (M10-5): who may join a board, and which changes reach it and when. The
/// hub's clients run over long polling through the test server (<see cref="BoardListener"/>).
/// </summary>
public sealed class LiveBoardTests(ApiFactory api) : TransferTestBase(api)
{
    private Task<BoardListener> ListenAsync(string? email) => BoardListener.ConnectAsync(Api, email, Ct);

    [Fact]
    public async Task Tells_a_branchs_board_when_its_orders_change_and_no_other_board()
    {
        await using var auckland = await ListenAsync(TestData.AucklandStaffEmail);
        await auckland.JoinAsync(World.Auckland.Id, Ct);
        await using var hamilton = await ListenAsync(TestData.AdminEmail);
        await hamilton.JoinAsync(World.Hamilton.Id, Ct);
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        using var admin = await SignedInClientAsync(TestData.AdminEmail);

        var order = await CreateOrderAsync(staff, NewOrder());
        var created = await auckland.ChangesAsync(Ct);
        await ConfirmedAsync(staff, order);
        var confirmed = await auckland.ChangesAsync(Ct);
        await CreateOrderAsync(admin, NewOrder(branchId: World.Hamilton.Id));
        var atHamilton = await hamilton.ChangesAsync(Ct);

        Assert.Equal([World.Auckland.Id], created);
        Assert.Equal([World.Auckland.Id], confirmed);
        Assert.Equal([World.Hamilton.Id], atHamilton);
        Assert.Empty(await auckland.UnreadAsync(Ct));

        // A board that is left hears nothing more.
        await auckland.LeaveAsync(World.Auckland.Id, Ct);
        await CreateOrderAsync(staff, NewOrder());
        Assert.Empty(await auckland.UnreadAsync(Ct));
    }

    [Fact]
    public async Task Tells_both_ends_of_a_transfer()
    {
        await using var admin = await ListenAsync(TestData.AdminEmail);
        await admin.JoinAsync(World.Auckland.Id, Ct);
        await admin.JoinAsync(World.Hamilton.Id, Ct);
        await admin.JoinAsync(World.Sydney.Id, Ct);
        using var manager = await SignedInClientAsync(TestData.NorthManagerEmail);

        await RequestedAsync(manager, NewTransfer());

        Assert.Equal([World.Auckland.Id, World.Hamilton.Id], (await admin.ChangesAsync(Ct)).Order());
        Assert.Empty(await admin.UnreadAsync(Ct));
    }

    [Fact]
    public async Task Lets_a_user_join_only_the_boards_they_may_read()
    {
        await using var staff = await ListenAsync(TestData.AucklandStaffEmail);
        await using var manager = await ListenAsync(TestData.NorthManagerEmail);

        await staff.JoinAsync(World.Auckland.Id, Ct);
        await manager.JoinAsync(World.Auckland.Id, Ct);
        await manager.JoinAsync(World.Hamilton.Id, Ct);
        var otherBranch = await Assert.ThrowsAsync<HubException>(() => staff.JoinAsync(World.Hamilton.Id, Ct));
        var otherRegion = await Assert.ThrowsAsync<HubException>(() => manager.JoinAsync(World.Sydney.Id, Ct));
        var unknown = await Assert.ThrowsAsync<HubException>(() => staff.JoinAsync(World.Sydney.Id + 100, Ct));

        Assert.EndsWith("Only people who work at this branch can see its board.", otherBranch.Message);
        Assert.EndsWith("Only people who work at this branch can see its board.", otherRegion.Message);
        Assert.EndsWith("There is no such branch.", unknown.Message);

        // A refused join leaves nothing behind.
        using var admin = await SignedInClientAsync(TestData.AdminEmail);
        await CreateOrderAsync(admin, NewOrder(branchId: World.Hamilton.Id));
        Assert.Equal([World.Hamilton.Id], await manager.ChangesAsync(Ct));
        Assert.Empty(await staff.UnreadAsync(Ct));
    }

    [Fact]
    public async Task Refuses_a_connection_without_a_session()
    {
        var refused = await Assert.ThrowsAsync<HttpRequestException>(() => ListenAsync(null));

        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
    }

    [Fact]
    public async Task Reads_the_user_again_on_each_join()
    {
        await using var staff = await ListenAsync(TestData.AucklandStaffEmail);
        await staff.JoinAsync(World.Auckland.Id, Ct);

        // The connection's claims still say Auckland; the join reads the user's new branch.
        await MoveAsync(World.AucklandStaff.Id, World.Hamilton.Id);
        await staff.JoinAsync(World.Hamilton.Id, Ct);
        await Assert.ThrowsAsync<HubException>(() => staff.JoinAsync(World.Auckland.Id, Ct));

        // A disabled user's join is refused and the connection closed.
        using var admin = await SignedInClientAsync(TestData.AdminEmail);
        (await admin.PostAsync(new Uri($"/api/users/{World.AucklandStaff.Id}/disable", UriKind.Relative), null, Ct)).EnsureSuccessStatusCode();
        await Assert.ThrowsAnyAsync<Exception>(() => staff.JoinAsync(World.Hamilton.Id, Ct));
        await staff.ClosedAsync(Ct);
    }

    [Fact]
    public async Task Tells_the_boards_when_the_transaction_commits_and_not_when_it_does_not()
    {
        await using var admin = await ListenAsync(TestData.AdminEmail);
        await admin.JoinAsync(World.Auckland.Id, Ct);
        await admin.JoinAsync(World.Hamilton.Id, Ct);
        var hamiltonMini = await Api.QueryAsync(db => db.Set<Asset>().Where(a => a.AssetTag == "EXC-0101").Select(a => a.Id).SingleAsync(Ct));

        await RepairInTransactionAsync(AucklandLoader.Id, (transaction, ct) => transaction.RollbackAsync(ct));
        await RepairInTransactionAsync(AucklandLoader.Id, (_, _) => Task.CompletedTask);
        var afterRollbacks = await admin.UnreadAsync(Ct);
        int[]? beforeCommit = null;
        await RepairInTransactionAsync(hamiltonMini, async (transaction, ct) =>
        {
            beforeCommit = await admin.UnreadAsync(ct);
            await transaction.CommitAsync(ct);
        });
        var afterCommit = await admin.ChangesAsync(Ct);

        Assert.Empty(afterRollbacks);
        Assert.Empty(beforeCommit ?? [-1]);
        Assert.Equal([World.Hamilton.Id], afterCommit);
    }

    [Fact]
    public async Task Tells_both_boards_when_an_asset_moves_outside_a_transaction()
    {
        await using var admin = await ListenAsync(TestData.AdminEmail);
        await admin.JoinAsync(World.Auckland.Id, Ct);
        await admin.JoinAsync(World.Hamilton.Id, Ct);
        await admin.JoinAsync(World.Sydney.Id, Ct);

        await using (var scope = Api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var asset = await db.Set<Asset>().SingleAsync(a => a.Id == AucklandLoader.Id, Ct);
            asset.BranchId = World.Hamilton.Id;
            await db.SaveChangesAsync(Ct);
        }

        Assert.Equal([World.Auckland.Id, World.Hamilton.Id], (await admin.ChangesAsync(Ct)).Order());
    }

    [Fact]
    public async Task Tells_the_board_when_expired_holds_are_released()
    {
        using (var staff = await SignedInClientAsync(TestData.AucklandStaffEmail))
        {
            var hold = await staff.PostAsJsonAsync(
                "/api/availability/holds",
                new { branchId = World.Auckland.Id, productId = Mini.Id, quantity = 1, startAt = Tomorrow8, endAt = Thursday17 },
                Ct);
            Assert.Equal(HttpStatusCode.Created, hold.StatusCode);
        }

        await using var board = await ListenAsync(TestData.AucklandStaffEmail);
        await board.JoinAsync(World.Auckland.Id, Ct);
        Api.Time.Advance(TimeSpan.FromMinutes(16));

        await using (var scope = Api.Services.CreateAsyncScope())
        {
            Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<HoldExpiry>().ReleaseExpiredAsync(Ct));
        }

        Assert.Equal([World.Auckland.Id], await board.ChangesAsync(Ct));
    }

    /// <summary>Sends an asset to repair in a transaction of its own, which <paramref name="end"/> ends.</summary>
    private async Task RepairInTransactionAsync(int assetId, Func<IDbContextTransaction, CancellationToken, Task> end)
    {
        await using var scope = Api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            var asset = await db.Set<Asset>().SingleAsync(a => a.Id == assetId, Ct);
            asset.Status = AssetStatus.UnderRepair;
            await db.SaveChangesAsync(Ct);
            await end(transaction, Ct);
        });
    }

    /// <summary>Moves a staff member to another branch without ending their sessions, as an admin's change does.</summary>
    private async Task MoveAsync(int userId, int branchId)
    {
        await using var scope = Api.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var user = await users.FindByIdAsync(userId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        user!.HomeBranchId = branchId;
        Assert.True((await users.UpdateAsync(user)).Succeeded);
    }
}
