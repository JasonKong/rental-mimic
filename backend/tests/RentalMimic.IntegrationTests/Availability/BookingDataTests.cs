using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.IntegrationTests.Infrastructure;

namespace RentalMimic.IntegrationTests.Availability;

/// <summary>The Bookings table keeps its own rules, whatever code writes to it.</summary>
public sealed class BookingDataTests(ApiFactory api) : ApiTest(api)
{
    private static readonly DateTimeOffset Start = new(2027, 3, 1, 8, 0, 0, TimeSpan.FromHours(13));

    [Fact]
    public async Task A_booking_keeps_its_period_group_and_who_made_it()
    {
        var asset = await AssetAsync();
        var group = Guid.CreateVersion7();
        var hold = Hold(asset, group);

        await Api.SaveAsync(hold);

        var saved = await Api.QueryAsync(db => db.Set<Booking>().SingleAsync(b => b.Id == hold.Id, Ct));
        Assert.Equal((group, BookingKind.Hold, BookingStatus.Active), (saved.GroupId, saved.Kind, saved.Status));
        Assert.Equal((Start, Start.AddHours(9), Start.AddHours(10)), (saved.StartAt, saved.EndAt, saved.BlockedUntil));
        Assert.Equal(Api.Time.GetUtcNow(), saved.CreatedAt);
    }

    public static TheoryData<string, Action<Booking>> Broken() => new()
    {
        { "CK_Bookings_Period", b => b.EndAt = b.StartAt },
        { "CK_Bookings_Period", b => b.BlockedUntil = b.EndAt.AddMinutes(-1) },
        { "CK_Bookings_Expiry", b => b.ExpiresAt = null },
        { "CK_Bookings_Expiry", b => b.Kind = BookingKind.Maintenance },
    };

    [Theory]
    [MemberData(nameof(Broken))]
    public async Task The_database_refuses_a_booking_that_breaks_a_rule(string constraint, Action<Booking> breakIt)
    {
        var asset = await AssetAsync();
        var booking = Hold(asset, Guid.CreateVersion7());
        breakIt(booking);

        var error = await Assert.ThrowsAsync<DbUpdateException>(() => Api.SaveAsync(booking));

        Assert.Contains(constraint, error.InnerException?.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Live_bookings_are_found_through_a_filtered_index_that_covers_the_conflict_check()
    {
        var index = await Api.QueryAsync(db => db.Database.SqlQueryRaw<IndexRow>(
            """
            SELECT i.filter_definition AS [Filter],
                   (SELECT STRING_AGG(c.name, ',') WITHIN GROUP (ORDER BY ic.key_ordinal)
                    FROM sys.index_columns ic JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
                    WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.is_included_column = 0) AS [Keys],
                   (SELECT STRING_AGG(c.name, ',') WITHIN GROUP (ORDER BY c.name)
                    FROM sys.index_columns ic JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
                    WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.is_included_column = 1) AS [Included]
            FROM sys.indexes i
            WHERE i.name = 'IX_Bookings_AssetId_StartAt_Active'
            """).SingleAsync(Ct));

        Assert.Equal(("([Status]='Active')", "AssetId,StartAt", "BlockedUntil,ExpiresAt"), (index.Filter, index.Keys, index.Included));
    }

    private async Task<Asset> AssetAsync()
    {
        var world = await Api.CreateWorldAsync();
        var category = await Api.CreateCategoryAsync("Excavators", await Api.CreateCategoryAsync("Earthmoving"));
        var product = await Api.CreateProductAsync(category, "EXC-17", "Mini excavator");
        return await Api.CreateAssetAsync(product, world.Auckland, "EXC-0001");
    }

    private Booking Hold(Asset asset, Guid group) => new()
    {
        GroupId = group,
        AssetId = asset.Id,
        Kind = BookingKind.Hold,
        StartAt = Start,
        EndAt = Start.AddHours(9),
        BlockedUntil = Start.AddHours(10),
        ExpiresAt = Api.Time.GetUtcNow().AddMinutes(15),
    };

    private sealed record IndexRow(string Filter, string Keys, string Included);
}
