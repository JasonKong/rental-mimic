namespace RentalMimic.Api.Seed;

/// <summary><c>dotnet run -- seed</c>: fills the development database with <see cref="SeedData"/>.</summary>
public static class SeedCommand
{
    public const string Name = "seed";

    public const string PasswordKey = "Seed:Password";

    /// <summary>Seeds and returns the process exit code. Refuses to run outside Development.</summary>
    public static async Task<int> RunAsync(IServiceProvider services, TextWriter output, CancellationToken ct = default)
    {
        var environment = services.GetRequiredService<IHostEnvironment>();
        if (!environment.IsDevelopment())
        {
            await output.WriteLineAsync(
                $"Seeding runs only in the Development environment, not in {environment.EnvironmentName}.");
            return 1;
        }

        var password = services.GetRequiredService<IConfiguration>()[PasswordKey];
        if (string.IsNullOrEmpty(password))
        {
            await output.WriteLineAsync($"{PasswordKey} is not set; it is the password of every seeded user.");
            return 1;
        }

        await using var scope = services.CreateAsyncScope();
        var seeder = ActivatorUtilities.CreateInstance<DevSeeder>(scope.ServiceProvider);
        var result = await seeder.SeedAsync(password, ct);
        await output.WriteLineAsync(result.AddedNothing
            ? "Nothing to add: the database is already seeded."
            : $"Added {result.Regions} regions, {result.Branches} branches, {result.OpeningHours} opening hours, "
              + $"{result.Closures} closures, {result.Users} users, {result.Categories} categories, "
              + $"{result.Products} products, {result.Assets} assets, {result.StatusChanges} asset status changes, "
              + $"{result.MaintenanceBlocks} maintenance blocks, {result.Customers} customers, "
              + $"{result.PriceLists} price lists, {result.PriceRates} rates and {result.Orders} orders. "
              + $"Every user's password is {PasswordKey} in appsettings.Development.json.");
        return 0;
    }
}
