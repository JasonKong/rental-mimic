using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using RentalMimic.Api.Infrastructure.Storage;
using RentalMimic.Api.Modules.Payments;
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

    private readonly TestClock _clock = new(StartTime);

    /// <summary>The product images the API stores, kept in memory.</summary>
    public InMemoryImageStore Images { get; } = new();

    /// <summary>The current test's clock. Each test starts at <see cref="StartTime"/>.</summary>
    public FakeTimeProvider Time => _clock.Fake;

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
        _clock.Reset();
        Services.GetRequiredService<FakeGateway>().Reset();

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
                TablesToIgnore = [new Table("__EFMigrationsHistory"), new Table("DataProtectionKeys")],
            });
        }

        // The insert-only tables' triggers (the audit log, the branch payments, the invoices) refuse
        // every delete; only the reset may empty them.
        await ExecuteAsync(connection, TriggersSql("DISABLE"));
        try
        {
            await _respawner.ResetAsync(connection);
        }
        finally
        {
            await ExecuteAsync(connection, TriggersSql("ENABLE"));
        }
    }

    /// <summary><c>DISABLE</c> or <c>ENABLE</c> every trigger of every table that has one.</summary>
    private static string TriggersSql(string verb) => $"""
        DECLARE @sql nvarchar(max) = N'';
        SELECT @sql += N'{verb} TRIGGER ALL ON ' + QUOTENAME(s.name) + N'.' + QUOTENAME(t.name) + N'; '
            FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id
            WHERE EXISTS (SELECT 1 FROM sys.triggers tr WHERE tr.parent_id = t.object_id);
        EXEC sys.sp_executesql @sql;
        """;

    private static async Task ExecuteAsync(SqlConnection connection, string sql)
    {
        await using var command = new SqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:RentalMimic", ConnectionStringFor(AppDatabase));
        builder.UseSetting("Database:MigrateOnStartup", "true");
        builder.UseSetting("Logging:LogLevel:Default", "Warning");
        // Every test comes from the same address; SecurityTests and PublicAccessTests check the limits with hosts of their own.
        builder.UseSetting("RateLimiting:SignIn:PermitLimit", "1000000");
        builder.UseSetting("RateLimiting:Public:PermitLimit", "1000000");
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<TimeProvider>(_clock);
            services.AddSingleton<IImageStore>(Images);
            // Every test creates users; the production work factor would make hashing most of the run time.
            services.Configure<PasswordHasherOptions>(options => options.IterationCount = 1_000);

            // The application's background jobs would race Respawn between tests; tests run them by hand.
            foreach (var job in services
                .Where(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType?.Assembly == typeof(Program).Assembly)
                .ToList())
            {
                services.Remove(job);
            }
        });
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

    /// <summary>The API's JSON settings: camelCase names and enums as strings.</summary>
    protected static JsonSerializerOptions Json => TestJson.Options;

    /// <summary>
    /// A client that keeps cookies. It uses https because outside Development the session cookie
    /// is <c>Secure</c>, and a cookie container does not send a secure cookie over http.
    /// </summary>
    protected HttpClient CreateClient() =>
        Api.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });

    /// <summary>A client signed in as <paramref name="email"/>, who must exist.</summary>
    protected async Task<HttpClient> SignedInClientAsync(string email)
    {
        var client = CreateClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new { email, password = TestUsers.Password }, Ct);
        response.EnsureSuccessStatusCode();
        return client;
    }

    /// <summary>A client for one of the <see cref="World"/>'s people, or an anonymous one.</summary>
    protected async Task<HttpClient> ClientForAsync(Actor actor) => actor switch
    {
        Actor.Admin => await SignedInClientAsync(TestData.AdminEmail),
        Actor.OwnManager => await SignedInClientAsync(TestData.NorthManagerEmail),
        Actor.OtherManager => await SignedInClientAsync(TestData.AustraliaManagerEmail),
        Actor.Staff => await SignedInClientAsync(TestData.AucklandStaffEmail),
        _ => CreateClient(),
    };

    public virtual async ValueTask InitializeAsync() => await Api.ResetAsync();

    public virtual ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
