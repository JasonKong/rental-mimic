using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RentalMimic.Api.Infrastructure;
using RentalMimic.Api.Infrastructure.Data;

namespace RentalMimic.IntegrationTests.Infrastructure;

/// <summary>
/// The design's M11 rule that the Slugs migration makes slugs for the rows already there from
/// their names, with the same rules as the API, and adds the id to any that would clash. It runs
/// the migrations in a database of its own, so the application database stays untouched.
/// </summary>
public sealed class SlugMigrationTests(ApiFactory api) : ApiTest(api)
{
    private const string Database = "SlugMigrationTests";
    private const string BeforeSlugs = "20261207160948_AuditEntries";
    private const string LongName = "Heavy Duty Ride On Concrete Floor Grinder With Dust Extraction And Spare Discs";

    [Fact]
    public async Task The_migration_makes_slugs_from_names_and_adds_the_id_to_clashes()
    {
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(Api.ConnectionStringFor(Database))
            .Options);
        await db.Database.EnsureDeletedAsync(Ct);
        try
        {
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync(BeforeSlugs, Ct);
            await ExecuteAsync($"""
                DECLARE @now datetimeoffset = SYSDATETIMEOFFSET();
                INSERT INTO Regions (Code, Name, Currency, TaxRate, CreatedAt) VALUES ('NZ', 'New Zealand', 'NZD', 0.15, @now);
                DECLARE @region int = SCOPE_IDENTITY();
                INSERT INTO Branches (Code, Name, RegionId, TimeZoneId, AddressLine, City, Postcode, Phone, IsActive, CreatedAt)
                VALUES ('AKL', N'Auckland Central', @region, 'Pacific/Auckland', '1 Main Street', 'Auckland', '1010', '09 000 0000', 1, @now),
                       ('WLG', N'Wellington — Harbour', @region, 'Pacific/Auckland', '1 Quay Street', 'Wellington', '6011', '04 000 0000', 1, @now);
                INSERT INTO Categories (Name, SortOrder, CreatedAt)
                VALUES (N'Earthmoving', 0, @now), (N'Access & Lifting', 1, @now), (N'Access / Lifting', 2, @now), (N'!!!', 3, @now);
                DECLARE @earthmoving int = (SELECT Id FROM Categories WHERE Name = N'Earthmoving');
                INSERT INTO Categories (ParentId, Name, SortOrder, CreatedAt) VALUES (@earthmoving, N'Élite Mini Excavators', 0, @now);
                INSERT INTO Products (CategoryId, Sku, Name, Description, Specs, TurnaroundMinutes, IsActive, CreatedAt)
                VALUES (@earthmoving, 'P1', N'1.7 t Mini Excavator', N'', N'[]', 60, 1, @now),
                       (@earthmoving, 'P2', N'{LongName}', N'', N'[]', 60, 1, @now),
                       (@earthmoving, 'P3', N'1.7 t mini-excavator', N'', N'[]', 60, 1, @now);
                """);

            await migrator.MigrateAsync(cancellationToken: Ct);

            var categories = await SlugsAsync("Categories");
            Assert.Equal("earthmoving", categories["Earthmoving"].Slug);
            Assert.Equal("access-lifting", categories["Access & Lifting"].Slug);
            Assert.Equal($"access-lifting-{categories["Access / Lifting"].Id}", categories["Access / Lifting"].Slug);
            Assert.Equal($"category-{categories["!!!"].Id}", categories["!!!"].Slug);
            Assert.Equal(Slugs.From("Élite Mini Excavators"), categories["Élite Mini Excavators"].Slug);

            var products = await SlugsAsync("Products");
            Assert.Equal(Slugs.From("1.7 t Mini Excavator"), products["1.7 t Mini Excavator"].Slug);
            Assert.Equal(Slugs.From(LongName), products[LongName].Slug);
            Assert.Equal($"1-7-t-mini-excavator-{products["1.7 t mini-excavator"].Id}", products["1.7 t mini-excavator"].Slug);

            var branches = await SlugsAsync("Branches");
            Assert.Equal("auckland-central", branches["Auckland Central"].Slug);
            Assert.Equal(Slugs.From("Wellington — Harbour"), branches["Wellington — Harbour"].Slug);

            Assert.All(categories.Values.Concat(products.Values).Concat(branches.Values), row => Assert.True(Slugs.IsValid(row.Slug), row.Slug));
        }
        finally
        {
            await db.Database.EnsureDeletedAsync(Ct);
        }
    }

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = new SqlConnection(Api.ConnectionStringFor(Database));
        await connection.OpenAsync(Ct);
        await using var command = new SqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private async Task<Dictionary<string, (int Id, string Slug)>> SlugsAsync(string table)
    {
        await using var connection = new SqlConnection(Api.ConnectionStringFor(Database));
        await connection.OpenAsync(Ct);
        await using var command = new SqlCommand($"SELECT Id, Name, Slug FROM [{table}]", connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new Dictionary<string, (int Id, string Slug)>(StringComparer.Ordinal);
        while (await reader.ReadAsync(Ct))
        {
            rows[reader.GetString(1)] = (reader.GetInt32(0), reader.GetString(2));
        }

        return rows;
    }
}
