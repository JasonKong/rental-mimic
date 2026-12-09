using Microsoft.EntityFrameworkCore;

namespace RentalMimic.Api.Infrastructure.Data;

/// <summary>
/// <c>dotnet RentalMimic.Api.dll migrate</c>: applies the pending migrations and exits (M14). A
/// deployment runs it as a step of its own, before the new version starts, with
/// <c>Database:MigrateOnStartup</c> off; it works in every environment, since that is its job.
/// </summary>
public static class MigrateCommand
{
    public const string Name = "migrate";

    /// <summary>Migrates and returns the process exit code. Running it again changes nothing.</summary>
    public static async Task<int> RunAsync(IServiceProvider services, TextWriter output, CancellationToken ct = default)
    {
        await using var scope = services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>().Database;

        var pending = (await database.GetPendingMigrationsAsync(ct)).ToList();
        if (pending.Count == 0)
        {
            await output.WriteLineAsync("Nothing to migrate: the database is up to date.");
            return 0;
        }

        await database.MigrateAsync(ct);
        await output.WriteLineAsync($"Applied {pending.Count} migrations, the last one {pending[^1]}.");
        return 0;
    }
}
