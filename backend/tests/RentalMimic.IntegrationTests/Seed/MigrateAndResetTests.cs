using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Seed;
using RentalMimic.IntegrationTests.Infrastructure;

namespace RentalMimic.IntegrationTests.Seed;

/// <summary>
/// The migrate and reset commands of the deployed demo (M14). They run against databases of their
/// own, on the shared container, which each test drops and creates empty first, as the deployed one is when its host has just made it: a host in the Demo environment, as
/// the deployed demo runs, with migrating and seeding on start switched off.
/// </summary>
public sealed class MigrateAndResetTests(ApiFactory api) : ApiTest(api)
{
    private const string Database = "RentalMimicDeploy";

    [Fact]
    public async Task Migrate_builds_an_empty_database_and_a_second_run_changes_nothing()
    {
        await DropDatabaseAsync();
        await using var host = DemoHost();

        var first = new StringWriter();
        var second = new StringWriter();
        Assert.Equal(0, await MigrateCommand.RunAsync(host.Services, first, Ct));
        Assert.Equal(0, await MigrateCommand.RunAsync(host.Services, second, Ct));

        Assert.StartsWith("Applied ", first.ToString(), StringComparison.Ordinal);
        Assert.StartsWith("Nothing to migrate", second.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, await CountAsync(host, db => db.Set<Region>().CountAsync(Ct)));
    }

    [Fact]
    public async Task Reset_leaves_the_seed_and_the_cookie_keys_and_nothing_a_visitor_added()
    {
        await DropDatabaseAsync();
        await using var host = DemoHost();
        Assert.Equal(0, await ResetCommand.RunAsync(host.Services, new StringWriter(), Ct));
        var seeded = await CountsAsync(host);

        await using (var scope = host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Add(new Region { Code = "VIS", Name = "A visitor's region", Currency = Currency.NZD, TaxRate = 0.15m });
            await db.SaveChangesAsync(Ct);
            _ = await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO DataProtectionKeys (FriendlyName, Xml) VALUES ('kept', '<key/>')", Ct);
        }

        var output = new StringWriter();
        Assert.Equal(0, await ResetCommand.RunAsync(host.Services, output, Ct));

        Assert.Equal(seeded, await CountsAsync(host));
        Assert.Equal(0, await CountAsync(host, db => db.Set<Region>().CountAsync(r => r.Code == "VIS", Ct)));
        Assert.Equal(1, await CountAsync(host, db => db.Database.SqlQueryRaw<int>(
            "SELECT COUNT(*) AS Value FROM DataProtectionKeys WHERE FriendlyName = 'kept'").SingleAsync(Ct)));
        Assert.Contains("Emptied the database", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reset_leaves_the_audit_logs_trigger_on()
    {
        await DropDatabaseAsync();
        await using var host = DemoHost();
        Assert.Equal(0, await ResetCommand.RunAsync(host.Services, new StringWriter(), Ct));

        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var disabled = await db.Database.SqlQueryRaw<int>(
            "SELECT CAST(is_disabled AS int) AS Value FROM sys.triggers WHERE name = 'AuditEntries_InsertOnly'").SingleAsync(Ct);

        Assert.Equal(0, disabled);
    }

    [Fact]
    public async Task Reset_refuses_to_run_outside_the_Demo_environment_and_deletes_nothing()
    {
        await Api.SaveAsync(new Region { Code = "KEP", Name = "Kept", Currency = Currency.NZD, TaxRate = 0.15m });
        var output = new StringWriter();

        var exit = await ResetCommand.RunAsync(Api.Services, output, Ct);

        Assert.Equal(1, exit);
        Assert.Contains("only in the Demo environment", output.ToString(), StringComparison.Ordinal);
        Assert.Equal(1, await Api.QueryAsync(db => db.Set<Region>().CountAsync(r => r.Code == "KEP", Ct)));
    }

    [Fact]
    public async Task Reset_needs_the_seed_password()
    {
        await DropDatabaseAsync();
        await using var host = DemoHost(password: "");
        var output = new StringWriter();

        Assert.Equal(1, await ResetCommand.RunAsync(host.Services, output, Ct));
        Assert.Contains(SeedCommand.PasswordKey, output.ToString(), StringComparison.Ordinal);
    }

    private WebApplicationFactory<Program> DemoHost(string password = TestUsers.Password) =>
        Api.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Demo");
            // Added last, so they win over appsettings.Demo.json, which migrates and seeds on start.
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:RentalMimic"] = Api.ConnectionStringFor(Database),
                ["Database:MigrateOnStartup"] = "false",
                ["Seed:OnStartup"] = "false",
                ["Seed:Password"] = password,
            }));
        });

    private async Task DropDatabaseAsync()
    {
        await using var connection = new SqlConnection(Api.ConnectionStringFor("master"));
        await connection.OpenAsync(Ct);
        await using var command = new SqlCommand(
            $"IF DB_ID('{Database}') IS NOT NULL BEGIN ALTER DATABASE [{Database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{Database}]; END; CREATE DATABASE [{Database}];",
            connection);
        _ = await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<T> CountAsync<T>(WebApplicationFactory<Program> host, Func<AppDbContext, Task<T>> query)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    private Task<(int Regions, int Branches, int Users, int Products, int Assets, int Orders)> CountsAsync(WebApplicationFactory<Program> host) =>
        CountAsync(host, async db => (
            await db.Set<Region>().CountAsync(Ct),
            await db.Set<Branch>().CountAsync(Ct),
            await db.Users.CountAsync(Ct),
            await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM Products").SingleAsync(Ct),
            await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM Assets").SingleAsync(Ct),
            await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM Orders").SingleAsync(Ct)));
}
