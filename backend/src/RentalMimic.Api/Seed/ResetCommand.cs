using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure;
using RentalMimic.Api.Infrastructure.Data;

namespace RentalMimic.Api.Seed;

/// <summary>
/// <c>dotnet RentalMimic.Api.dll reset</c>: the public demo's nightly reset (M14). It migrates,
/// empties every table, then seeds again, so the demo is as a visitor first found it. It runs only
/// in the Demo environment, since it deletes everything, and never drops the database: a managed
/// database such as Azure SQL's free one is not something to recreate every night.
/// </summary>
public static class ResetCommand
{
    public const string Name = "reset";

    /// <summary>Tables that hold no demo data: what the migrations did and the cookies' keys.</summary>
    private static readonly string[] Kept = ["__EFMigrationsHistory", "DataProtectionKeys"];

    /// <summary>
    /// Every table but <see cref="Kept"/> is emptied with its constraints switched off, in no
    /// particular order, and switched on again and checked. The insert-only tables' triggers (the
    /// audit log, the branch payments and the invoices) refuse deletes, so every trigger is disabled
    /// around the delete and enabled again, in the same transaction.
    /// </summary>
    private const string EmptyEverything = """
        DECLARE @withTriggers nvarchar(max) = N'', @triggersOn nvarchar(max) = N'';
        SELECT @withTriggers += N'DISABLE TRIGGER ALL ON ' + QUOTENAME(s.name) + N'.' + QUOTENAME(t.name) + N'; ',
               @triggersOn += N'ENABLE TRIGGER ALL ON ' + QUOTENAME(s.name) + N'.' + QUOTENAME(t.name) + N'; '
            FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id
            WHERE EXISTS (SELECT 1 FROM sys.triggers tr WHERE tr.parent_id = t.object_id);
        EXEC sys.sp_executesql @withTriggers;
        DECLARE @tables TABLE (Name nvarchar(300));
        INSERT INTO @tables
            SELECT QUOTENAME(s.name) + N'.' + QUOTENAME(t.name)
            FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id
            WHERE t.name NOT IN (N'__EFMigrationsHistory', N'DataProtectionKeys');
        DECLARE @sql nvarchar(max) = N'';
        SELECT @sql += N'ALTER TABLE ' + Name + N' NOCHECK CONSTRAINT ALL; ' FROM @tables;
        SELECT @sql += N'DELETE FROM ' + Name + N'; ' FROM @tables;
        SELECT @sql += N'ALTER TABLE ' + Name + N' WITH CHECK CHECK CONSTRAINT ALL; ' FROM @tables;
        EXEC sys.sp_executesql @sql;
        EXEC sys.sp_executesql @triggersOn;
        """;

    public static async Task<int> RunAsync(IServiceProvider services, TextWriter output, CancellationToken ct = default)
    {
        var environment = services.GetRequiredService<IHostEnvironment>();
        if (!environment.IsDemo())
        {
            await output.WriteLineAsync(
                $"Reset runs only in the Demo environment, not in {environment.EnvironmentName}: it deletes everything.");
            return 1;
        }

        if (string.IsNullOrEmpty(services.GetRequiredService<IConfiguration>()[SeedCommand.PasswordKey]))
        {
            await output.WriteLineAsync($"{SeedCommand.PasswordKey} is not set; it is the password of every seeded user.");
            return 1;
        }

        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Database.MigrateAsync(ct);
            await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                await using var transaction = await db.Database.BeginTransactionAsync(ct);
                _ = await db.Database.ExecuteSqlRawAsync(EmptyEverything, ct);
                await transaction.CommitAsync(ct);
            });
        }

        await output.WriteLineAsync($"Emptied the database, keeping {string.Join(" and ", Kept)}.");
        return await SeedCommand.RunAsync(services, output, ct);
    }
}
