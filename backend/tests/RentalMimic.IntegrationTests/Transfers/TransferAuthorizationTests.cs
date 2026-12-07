using System.Net;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Modules.Transfers;
using RentalMimic.IntegrationTests.Infrastructure;

namespace RentalMimic.IntegrationTests.Transfers;

/// <summary>
/// Every role against every transfer endpoint, for a transfer from Auckland to Hamilton. Anyone who
/// works at either end may read it; region managers plan and cancel transfers within their region,
/// admins between any two branches; the source's people dispatch it and the destination's receive
/// it. A transfer outside the user's scope is 404.
/// </summary>
public sealed class TransferAuthorizationTests(ApiFactory api) : TransferTestBase(api)
{
    private static readonly (string Endpoint, int[] Expected)[] Rows =
    [
        //                                     Admin OwnMgr OtherMgr Staff Anon
        ("GET /transfers",                      [200, 200, 200, 200, 401]),
        ("POST /transfers",                     [201, 201, 403, 403, 401]),
        ("GET /transfers/candidates",           [200, 200, 403, 403, 401]),
        ("GET /transfers/akl-ham",              [200, 200, 404, 200, 401]),
        ("POST /transfers/akl-ham/dispatch",    [200, 200, 404, 200, 401]),
        ("POST /transfers/akl-ham/receive",     [200, 200, 404, 403, 401]),
        ("POST /transfers/akl-ham/cancel",      [200, 200, 404, 403, 401]),
    ];

    public static TheoryData<string, Actor, int> Cases() => MatrixAssert.Cases(Rows);

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Each_role_may_do_exactly_what_the_design_allows(string endpoint, Actor actor, int expected)
    {
        TransferResponse transfer;
        using (var admin = await SignedInClientAsync(TestData.AdminEmail))
        {
            transfer = await RequestedAsync(admin, NewTransfer());
        }

        // A dispatch waits for Tuesday 09:00, and a receipt comes after the dispatch.
        if (endpoint is "POST /transfers/akl-ham/dispatch" or "POST /transfers/akl-ham/receive")
        {
            using var admin = await LaterAsync(TimeSpan.FromHours(11), TestData.AdminEmail);
            if (endpoint is "POST /transfers/akl-ham/receive")
            {
                transfer = await ActedAsync(admin, transfer, "dispatch");
                Api.Time.Advance(TimeSpan.FromHours(1));
            }
        }

        using var client = await ClientForAsync(actor);

        var response = endpoint switch
        {
            "GET /transfers" => await SendAsync(client, HttpMethod.Get, "/api/transfers"),
            "POST /transfers" => await PostTransferAsync(client, NewTransfer(assetIds: [AucklandMinis[1].Id])),
            "GET /transfers/candidates" => await SendAsync(
                client, HttpMethod.Get, $"/api/transfers/candidates?branchId={World.Auckland.Id}&productId={Mini.Id}&dispatchAt={Tuesday9}"),
            "GET /transfers/akl-ham" => await SendAsync(client, HttpMethod.Get, $"/api/transfers/{transfer.Id}"),
            "POST /transfers/akl-ham/dispatch" => await ActAsync(client, transfer, "dispatch"),
            "POST /transfers/akl-ham/receive" => await ActAsync(client, transfer, "receive"),
            "POST /transfers/akl-ham/cancel" => await ActAsync(client, transfer, "cancel", new { }),
            _ => throw new ArgumentOutOfRangeException(nameof(endpoint), endpoint, "Not in the matrix."),
        };

        await MatrixAssert.StatusAsync(response, expected);
    }

    [Fact]
    public async Task The_destinations_staff_receive_a_transfer_but_do_not_dispatch_or_cancel_it()
    {
        TransferResponse transfer;
        using (var manager = await ClientForAsync(Actor.OwnManager))
        {
            transfer = await RequestedAsync(manager, NewTransfer());
        }

        using var hamilton = await LaterAsync(TimeSpan.FromHours(11), HamiltonStaffEmail);
        Assert.Empty((await GetTransferAsync(hamilton, transfer.Id)).AllowedActions);

        var dispatch = await ActAsync(hamilton, transfer, "dispatch");
        var cancel = await ActAsync(hamilton, transfer, "cancel", new { });

        await MatrixAssert.StatusAsync(dispatch, 403);
        await MatrixAssert.StatusAsync(cancel, 403);
        using (var staff = await SignedInClientAsync(TestData.AucklandStaffEmail))
        {
            transfer = await ActedAsync(staff, transfer, "dispatch");
        }

        Api.Time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(TransferStatus.Received, (await ActedAsync(hamilton, transfer, "receive")).Status);
    }

    [Fact]
    public async Task Only_admins_plan_transfers_between_regions()
    {
        var sydneyNoon = "2027-03-03T12:00";
        using var manager = await ClientForAsync(Actor.OwnManager);
        using var admin = await ClientForAsync(Actor.Admin);

        var byManager = await PostTransferAsync(manager, NewTransfer(toBranchId: World.Sydney.Id, arriveAt: sydneyNoon));
        var byAdmin = await PostTransferAsync(admin, NewTransfer(toBranchId: World.Sydney.Id, arriveAt: sydneyNoon));

        await MatrixAssert.StatusAsync(byManager, 403);
        var transfer = await byAdmin.ReadOkJsonAsync<TransferResponse>(HttpStatusCode.Created);
        Assert.Equal(TimeSpan.FromHours(11), transfer.ArriveAt.Offset);
        using var australia = await ClientForAsync(Actor.OtherManager);
        Assert.Equal([transfer.Id], (await GetAsync<PagedResult<TransferSummary>>(australia, "/api/transfers")).Items.Select(t => t.Id));
        Assert.Empty((await GetTransferAsync(australia, transfer.Id)).AllowedActions);
    }

    [Theory]
    [InlineData(TestData.AdminEmail, new[] { "AKL-HAM", "AKL-TGA", "HAM-TGA" })]
    [InlineData(TestData.NorthManagerEmail, new[] { "AKL-HAM", "AKL-TGA", "HAM-TGA" })]
    [InlineData(TestData.AustraliaManagerEmail, new string[0])]
    [InlineData(TestData.AucklandStaffEmail, new[] { "AKL-HAM", "AKL-TGA" })]
    [InlineData(HamiltonStaffEmail, new[] { "AKL-HAM", "HAM-TGA" })]
    public async Task Lists_hold_only_the_transfers_with_an_end_in_the_users_scope(string email, string[] expected)
    {
        var tauranga = await Api.CreateBranchAsync(World.North, "TGA01", "Tauranga");
        await Api.OpenAsync(tauranga);
        var hamiltonMini = await Api.CreateAssetAsync(Mini, World.Hamilton, "EXC-0102");
        using (var manager = await ClientForAsync(Actor.OwnManager))
        {
            await RequestedAsync(manager, NewTransfer());
            await RequestedAsync(manager, NewTransfer(toBranchId: tauranga.Id, assetIds: [AucklandMinis[1].Id]));
            await RequestedAsync(manager, NewTransfer(fromBranchId: World.Hamilton.Id, toBranchId: tauranga.Id, assetIds: [hamiltonMini.Id]));
        }

        using var client = await SignedInClientAsync(email);
        var list = await GetAsync<PagedResult<TransferSummary>>(client, "/api/transfers");

        Assert.Equal(
            expected.Order(StringComparer.Ordinal),
            list.Items.Select(t => $"{t.From.Code[..3]}-{t.To.Code[..3]}").Order(StringComparer.Ordinal));
    }
}
