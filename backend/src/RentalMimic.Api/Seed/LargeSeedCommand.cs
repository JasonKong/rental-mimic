using System.Diagnostics;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;

namespace RentalMimic.Api.Seed;

/// <summary>
/// <c>dotnet run -- seed-large</c>: builds <see cref="Database"/> on the configured server from
/// nothing, for measuring the main queries at size: the migrations, the development seed, then
/// <see cref="LargeSeeder"/>'s assets, orders and bookings. The configured database is never
/// touched: <see cref="UseItsDatabase"/> points the application at <see cref="Database"/> before
/// it is built, and the command drops and recreates only a database of that name.
/// </summary>
public static class LargeSeedCommand
{
    public const string Name = "seed-large";

    public const string Database = "RentalMimicLarge";

    /// <summary>Points the application at <see cref="Database"/>, on the configured server; call it before building.</summary>
    public static void UseItsDatabase(ConfigurationManager configuration)
    {
        var configured = configuration.GetConnectionString(DataSetup.ConnectionStringName)
            ?? throw new InvalidOperationException($"Connection string '{DataSetup.ConnectionStringName}' is not configured.");
        configuration[$"ConnectionStrings:{DataSetup.ConnectionStringName}"] =
            new SqlConnectionStringBuilder(configured) { InitialCatalog = Database }.ConnectionString;

        // The command recreates the database and migrates it itself.
        configuration["Database:MigrateOnStartup"] = "false";
    }

    /// <summary>Builds the database and returns the process exit code. Refuses to run outside Development.</summary>
    public static async Task<int> RunAsync(IServiceProvider services, TextWriter output, CancellationToken ct = default)
    {
        var environment = services.GetRequiredService<IHostEnvironment>();
        if (!environment.IsDevelopment())
        {
            await output.WriteLineAsync($"{Name} runs only in the Development environment, not in {environment.EnvironmentName}.");
            return 1;
        }

        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var target = db.Database.GetDbConnection().Database;
        if (target != Database)
        {
            await output.WriteLineAsync($"{Name} writes only to {Database}, and the connection points at {target}.");
            return 1;
        }

        var clock = Stopwatch.StartNew();
        await output.WriteLineAsync($"Recreating {Database} and applying the migrations...");
        await db.Database.EnsureDeletedAsync(ct);
        await db.Database.MigrateAsync(ct);

        var seeded = await SeedCommand.RunAsync(services, output, ct);
        if (seeded != 0)
        {
            return seeded;
        }

        await output.WriteLineAsync("Adding assets, orders and bookings...");
        var seeder = ActivatorUtilities.CreateInstance<LargeSeeder>(scope.ServiceProvider);
        var result = await seeder.FillAsync(LargeSeedSize.Default, output, ct);
        await output.WriteLineAsync(
            $"Added {result.Assets} assets and {result.Orders} orders, with {result.OrderBookings} order bookings, "
            + $"{result.MaintenanceBookings} maintenance blocks, {result.ReleasedHolds} released holds, "
            + $"{result.ReceivedTransfers} received transfers and {result.RequestedTransfers} requested ones, in {clock.Elapsed:m\\:ss}. "
            + $"{Database} now has {result.TotalAssets} assets and {result.TotalBookings} bookings.");
        return 0;
    }
}
