using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Respawn;
using Respawn.Graph;
using Testcontainers.MsSql;

[assembly: AssemblyFixture(typeof(RentalMimic.IntegrationTests.Infrastructure.ApiFactory))]

// Every test class shares one database and resets it before each test, so tests run one at a
// time: xunit.runner.json turns off parallel test collections.

namespace RentalMimic.IntegrationTests.Infrastructure;

/// <summary>
/// One SQL Server container and one API host for the whole test run. The API runs with the
/// <c>Testing</c> environment, migrates its database on start, and reads time from <see cref="Time"/>.
/// </summary>
public sealed class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    /// <summary>The same image tag as compose.yaml.</summary>
    public const string SqlServerImage = "mcr.microsoft.com/mssql/server:2022-CU27-GDR2-ubuntu-22.04";

    public const string AppDatabase = "RentalMimicTests";

    private readonly MsSqlContainer _sqlServer = new MsSqlBuilder(SqlServerImage).Build();
    private Respawner? _respawner;

    public static readonly DateTimeOffset StartTime = new(2027, 3, 1, 9, 0, 0, TimeSpan.Zero);

    public FakeTimeProvider Time { get; } = new(StartTime);

    public string ConnectionStringFor(string database) =>
        new SqlConnectionStringBuilder(_sqlServer.GetConnectionString()) { InitialCatalog = database }.ConnectionString;

    public async ValueTask InitializeAsync()
    {
        await _sqlServer.StartAsync();
        _ = Server; // Starts the host, which applies the migrations.
    }

    /// <summary>Deletes every row in the application database and resets the clock.</summary>
    public async Task ResetAsync()
    {
        Time.SetUtcNow(StartTime);

        await using var connection = new SqlConnection(ConnectionStringFor(AppDatabase));
        await connection.OpenAsync();
        if (_respawner is null)
        {
            // Respawn needs at least one table; before the first migration there is nothing to reset.
            await using var count = new SqlCommand(
                "SELECT COUNT(*) FROM sys.tables WHERE name <> '__EFMigrationsHistory'", connection);
            if ((int)(await count.ExecuteScalarAsync() ?? 0) == 0)
            {
                return;
            }

            _respawner = await Respawner.CreateAsync(connection, new RespawnerOptions
            {
                DbAdapter = DbAdapter.SqlServer,
                TablesToIgnore = [new Table("__EFMigrationsHistory")],
            });
        }

        await _respawner.ResetAsync(connection);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:RentalMimic", ConnectionStringFor(AppDatabase));
        builder.UseSetting("Database:MigrateOnStartup", "true");
        builder.UseSetting("Logging:LogLevel:Default", "Warning");
        builder.ConfigureTestServices(services => services.AddSingleton<TimeProvider>(Time));
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        await _sqlServer.DisposeAsync();
    }
}

/// <summary>Base class for tests against the API: the database is empty when each test starts.</summary>
public abstract class ApiTest(ApiFactory api) : IAsyncLifetime
{
    protected ApiFactory Api { get; } = api;

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    public virtual async ValueTask InitializeAsync() => await Api.ResetAsync();

    public virtual ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
