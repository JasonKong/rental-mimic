using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Infrastructure.Security;

namespace RentalMimic.IntegrationTests.Infrastructure;

/// <summary>
/// The audit interceptor, rowversion concurrency and paging, against real SQL Server, on a
/// small test-only model in its own database so the application schema stays untouched.
/// </summary>
public sealed class DataTests(ApiFactory api) : ApiTest(api)
{
    private const string Database = "InfrastructureTests";
    private static readonly SemaphoreSlim SchemaLock = new(1, 1);
    private static bool _schemaCreated;

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2027, 1, 15, 22, 30, 0, TimeSpan.Zero));
    private readonly FixedUser _user = new(7);

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        await SchemaLock.WaitAsync(Ct);
        try
        {
            await using var db = CreateContext();
            if (!_schemaCreated)
            {
                await db.Database.EnsureDeletedAsync(Ct);
                await db.Database.EnsureCreatedAsync(Ct);
                _schemaCreated = true;
            }

            await db.Widgets.ExecuteDeleteAsync(Ct);
        }
        finally
        {
            SchemaLock.Release();
        }
    }

    [Fact]
    public async Task The_application_database_is_migrated_on_start()
    {
        await using var connection = new SqlConnection(Api.ConnectionStringFor(ApiFactory.AppDatabase));
        await connection.OpenAsync(Ct);
        await using var command = new SqlCommand("SELECT OBJECT_ID(N'dbo.__EFMigrationsHistory')", connection);

        Assert.NotEqual(DBNull.Value, await command.ExecuteScalarAsync(Ct));
    }

    [Fact]
    public async Task Inserting_records_who_created_it_and_when()
    {
        await using var db = CreateContext();
        var widget = new Widget { Name = "first" };
        db.Widgets.Add(widget);

        await db.SaveChangesAsync(Ct);

        Assert.Equal(_time.GetUtcNow(), widget.CreatedAt);
        Assert.Equal(7, widget.CreatedBy);
        Assert.Null(widget.UpdatedAt);
        Assert.Null(widget.UpdatedBy);
    }

    [Fact]
    public async Task Updating_records_who_changed_it_and_keeps_the_creation()
    {
        var created = await InsertAsync("before");
        _time.Advance(TimeSpan.FromHours(2));
        _user.Id = 9;

        await using (var db = CreateContext())
        {
            var widget = await db.Widgets.SingleAsync(w => w.Id == created.Id, Ct);
            widget.Name = "after";
            widget.CreatedAt = DateTimeOffset.MinValue; // must be ignored
            await db.SaveChangesAsync(Ct);
        }

        await using var check = CreateContext();
        var saved = await check.Widgets.AsNoTracking().SingleAsync(w => w.Id == created.Id, Ct);
        Assert.Equal(created.CreatedAt, saved.CreatedAt);
        Assert.Equal(7, saved.CreatedBy);
        Assert.Equal(_time.GetUtcNow(), saved.UpdatedAt);
        Assert.Equal(9, saved.UpdatedBy);
        Assert.NotEqual(created.RowVersion, saved.RowVersion);
    }

    [Fact]
    public async Task Saving_over_a_stale_rowversion_throws_a_concurrency_exception()
    {
        var created = await InsertAsync("shared");
        await using (var other = CreateContext())
        {
            var widget = await other.Widgets.SingleAsync(w => w.Id == created.Id, Ct);
            widget.Name = "changed by someone else";
            await other.SaveChangesAsync(Ct);
        }

        await using var db = CreateContext();
        var stale = await db.Widgets.SingleAsync(w => w.Id == created.Id, Ct);
        db.Entry(stale).Property(w => w.RowVersion).OriginalValue = created.RowVersion;
        stale.Name = "my change";

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => db.SaveChangesAsync(Ct));
    }

    [Fact]
    public async Task Pages_hold_the_right_slice_and_the_total()
    {
        await using (var db = CreateContext())
        {
            db.Widgets.AddRange(Enumerable.Range(1, 45).Select(i => new Widget { Name = $"w{i:00}" }));
            await db.SaveChangesAsync(Ct);
        }

        await using var query = CreateContext();
        var ordered = query.Widgets.OrderBy(w => w.Name).Select(w => w.Name);
        var third = await ordered.ToPagedResultAsync(3, 20, Ct);
        var beyond = await ordered.ToPagedResultAsync(9, 20, Ct);

        Assert.Equal(["w41", "w42", "w43", "w44", "w45"], third.Items);
        Assert.Equal((3, 20, 45), (third.Page, third.PageSize, third.Total));
        Assert.Empty(beyond.Items);
        Assert.Equal(45, beyond.Total);
    }

    private async Task<Widget> InsertAsync(string name)
    {
        await using var db = CreateContext();
        var widget = new Widget { Name = name };
        db.Widgets.Add(widget);
        await db.SaveChangesAsync(Ct);
        return widget;
    }

    private InfrastructureDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<InfrastructureDbContext>()
            .UseSqlServer(Api.ConnectionStringFor(Database))
            .AddInterceptors(new AuditInterceptor(_time, _user))
            .Options);

    private sealed class FixedUser(int? id) : ICurrentUser
    {
        public int? Id { get; set; } = id;

        public int? UserId => Id;
    }
}

public sealed class Widget : AuditableEntity
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public byte[] RowVersion { get; set; } = [];
}

public sealed class InfrastructureDbContext(DbContextOptions<InfrastructureDbContext> options) : DbContext(options)
{
    public DbSet<Widget> Widgets => Set<Widget>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.Entity<Widget>(widget =>
        {
            widget.Property(w => w.Name).HasMaxLength(50);
            widget.Property(w => w.RowVersion).IsRowVersion();
        });
}
