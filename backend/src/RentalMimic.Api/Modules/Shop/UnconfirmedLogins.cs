using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Infrastructure.Telemetry;
using RentalMimic.Api.Modules.Auth;

namespace RentalMimic.Api.Modules.Shop;

/// <summary>
/// Deletes the customer logins whose email was never confirmed, seven days after they were made
/// (M22). A login's age is that of its first registration in the audit log, which keeps one line
/// for each deletion, without the email address.
/// </summary>
public static class UnconfirmedLogins
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);

    public const int Batch = 500;

    public static async Task<int> DeleteAsync(AppDbContext db, AuditLog audit, DateTimeOffset now, CancellationToken ct)
    {
        var before = now - Lifetime;
        var due = await db.Users
            .Where(u => u.Kind == UserKind.Customer && !u.EmailConfirmed && u.CustomerId == null && u.ClosedAt == null && u.IsActive
                && db.AuditEntries().Any(e => e.SubjectUserId == u.Id && e.Kind == AuditKind.CustomerRegistered && e.At <= before)
                && !db.Carts().Any(c => c.UserId == u.Id))
            .OrderBy(u => u.Id)
            .Select(u => u.Id)
            .Take(Batch)
            .ToListAsync(ct);
        var deleted = 0;
        foreach (var id in due)
        {
            // Confirming in the meantime keeps the login: the delete checks again.
            await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                await using var transaction = await db.Database.BeginTransactionAsync(ct);
                if (await db.Users.Where(u => u.Id == id && !u.EmailConfirmed).ExecuteDeleteAsync(ct) == 1)
                {
                    await audit.RecordAsync(
                        new AuditDraft(AuditKind.UnconfirmedLoginDeleted, id, "Deleted a login whose email was never confirmed.", Anonymous: true), ct);
                    deleted++;
                }

                await transaction.CommitAsync(ct);
            });
        }

        return deleted;
    }
}

/// <summary>Runs <see cref="UnconfirmedLogins"/> once a day, and once at start.</summary>
internal sealed partial class UnconfirmedLoginService(IServiceScopeFactory scopes, TimeProvider time, ILogger<UnconfirmedLoginService> logger)
    : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromDays(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, time);
        do
        {
            using var run = TelemetrySetup.Jobs.StartActivity("Delete unconfirmed logins");
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var services = scope.ServiceProvider;
                LogDeleted(await UnconfirmedLogins.DeleteAsync(
                    services.GetRequiredService<AppDbContext>(), services.GetRequiredService<AuditLog>(), time.GetUtcNow(), stoppingToken));
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogFailed(exception);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Deleted {Count} unconfirmed logins.")]
    private partial void LogDeleted(int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Deleting unconfirmed logins failed; the next run tries again.")]
    private partial void LogFailed(Exception exception);
}
