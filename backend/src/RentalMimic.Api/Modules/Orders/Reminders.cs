using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Sms;
using RentalMimic.Api.Infrastructure.Telemetry;
using RentalMimic.Api.Modules.Branches;

namespace RentalMimic.Api.Modules.Orders;

/// <summary>What a reminder is about (M19). Each is sent at most once for an order.</summary>
public enum ReminderKind
{
    /// <summary>A reserved order whose pickup is within the next 24 hours.</summary>
    PickupTomorrow,

    /// <summary>An order on rent whose planned return is within the next 24 hours.</summary>
    ReturnTomorrow,

    /// <summary>An order on rent more than 2 hours past its planned return.</summary>
    ReturnOverdue,

    /// <summary>A quote whose validity ends today or tomorrow, by the branch's date (M22).</summary>
    QuoteLapsing,
}

/// <summary>
/// An order as the planner sees it: its status, planned times and the reminders already sent. The
/// two dates matter only to a quote: the last day it can be confirmed, and today at its branch.
/// </summary>
public sealed record ReminderCandidate(
    int OrderId,
    OrderStatus Status,
    DateTimeOffset PickupAt,
    DateTimeOffset ReturnAt,
    IReadOnlySet<ReminderKind> Sent,
    DateOnly QuoteValidUntil = default,
    DateOnly Today = default);

/// <summary>
/// Which reminders an order is due for (M19). Pure: no <c>DbContext</c> and no clock; the time is
/// an argument.
/// </summary>
public static class ReminderPlanner
{
    /// <summary>How far ahead of a pickup or a return the reminder goes.</summary>
    public static readonly TimeSpan Ahead = TimeSpan.FromHours(24);

    /// <summary>How long after its planned return an order on rent is overdue.</summary>
    public static readonly TimeSpan OverdueAfter = TimeSpan.FromHours(2);

    public static IReadOnlyList<ReminderKind> Due(ReminderCandidate order, DateTimeOffset now)
    {
        var due = new List<ReminderKind>(2);
        switch (order.Status)
        {
            case OrderStatus.Quote when now < order.PickupAt
                && order.QuoteValidUntil >= order.Today && order.QuoteValidUntil <= order.Today.AddDays(1):
                due.Add(ReminderKind.QuoteLapsing);
                break;
            case OrderStatus.Reserved when now >= order.PickupAt - Ahead && now < order.PickupAt:
                due.Add(ReminderKind.PickupTomorrow);
                break;
            case OrderStatus.OnRent:
                if (now >= order.ReturnAt - Ahead && now < order.ReturnAt)
                {
                    due.Add(ReminderKind.ReturnTomorrow);
                }

                if (now >= order.ReturnAt + OverdueAfter)
                {
                    due.Add(ReminderKind.ReturnOverdue);
                }

                break;
        }

        return due.Where(kind => !order.Sent.Contains(kind)).ToList();
    }
}

/// <summary>A reminder that was sent for an order. The unique key on order and kind is what stops two runs both sending.</summary>
public sealed class OrderReminder
{
    public int Id { get; set; }

    public int OrderId { get; set; }

    public ReminderKind Kind { get; set; }

    public DateTimeOffset SentAt { get; set; }
}

internal sealed class OrderReminderConfiguration : IEntityTypeConfiguration<OrderReminder>
{
    public void Configure(EntityTypeBuilder<OrderReminder> reminder)
    {
        reminder.ToTable("OrderReminders");
        reminder.Property(r => r.Kind).HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        reminder.HasIndex(r => new { r.OrderId, r.Kind }).IsUnique();
        reminder.HasOne<Order>().WithMany().HasForeignKey(r => r.OrderId).OnDelete(DeleteBehavior.Restrict);
    }
}

/// <summary>
/// What the reminder job tells a customer, through the module that writes to customers: the Shop
/// module implements it, since the Orders module does not call the Shop module.
/// </summary>
public interface IReminderNotices
{
    /// <summary>
    /// Queues the email, and a text when the customer has a phone number (M22), inside the job's
    /// transaction. False when the customer has neither, so nothing was queued.
    /// </summary>
    Task<bool> SendAsync(Order order, ReminderKind kind, DateTimeOffset now, CancellationToken ct);
}

/// <summary>What one run of the reminder job did.</summary>
public sealed record ReminderJobRun(int Sent, int NoEmail);

/// <summary>
/// The reminder job (M19), run every 15 minutes by <see cref="ReminderJobService"/>: finds the
/// orders that are due a reminder by <see cref="ReminderPlanner"/> and, for each, writes the
/// <see cref="OrderReminder"/> row and the email in one transaction. A run that loses a race on the
/// unique key does nothing for that order.
/// </summary>
public sealed partial class ReminderJob(IServiceScopeFactory scopes, TimeProvider time, ILogger<ReminderJob> logger)
{
    public const int DefaultBatchSize = 100;

    /// <summary>The most batches one run takes, so a run always ends.</summary>
    public const int MaxBatches = 20;

    /// <summary>Orders taken at a time; a test sets a small one.</summary>
    public int BatchSize { get; init; } = DefaultBatchSize;

    /// <summary>
    /// Works through the due orders a batch at a time. An order with no email records nothing, so it
    /// is due again at the next batch: each run remembers the orders it has seen and asks for others,
    /// so those cannot fill every batch and starve the orders behind them.
    /// </summary>
    public async Task<ReminderJobRun> RunAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var (sent, noEmail) = (0, 0);
        var seen = new HashSet<int>();
        for (var batch = 0; batch < MaxBatches; batch++)
        {
            var ids = await DueIdsAsync(now, seen, ct);
            if (ids.Count == 0)
            {
                break;
            }

            foreach (var id in ids)
            {
                seen.Add(id);
                switch (await SendForAsync(id, now, ct))
                {
                    case Outcome.Sent:
                        sent++;
                        break;
                    case Outcome.NoEmail:
                        noEmail++;
                        break;
                }
            }
        }

        await using var texts = scopes.CreateAsyncScope();
        await texts.ServiceProvider.GetRequiredService<SmsDelivery>().SendPendingAsync(ct);
        return new ReminderJobRun(sent, noEmail);
    }

    private enum Outcome
    {
        None,
        Sent,
        NoEmail,
    }

    private async Task<List<int>> DueIdsAsync(DateTimeOffset now, IReadOnlySet<int> seen, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var soon = now + ReminderPlanner.Ahead;
        var enabled = db.Set<Branch>().Where(b => b.RemindersEnabled).Select(b => b.Id);
        var skip = seen.ToList();
        // A day either side of the quotes' two days, whatever a branch's time zone makes of today.
        var from = DateOnly.FromDateTime(now.UtcDateTime).AddDays(-1);
        var to = from.AddDays(4);
        var orders = await db.Orders().AsNoTracking()
            .Where(o => enabled.Contains(o.BranchId) && !skip.Contains(o.Id))
            .Where(o => (o.Status == OrderStatus.Reserved && o.PickupAt <= soon && o.PickupAt > now)
                || (o.Status == OrderStatus.OnRent && o.ReturnAt <= soon)
                || (o.Status == OrderStatus.Quote && o.QuoteValidUntil >= from && o.QuoteValidUntil <= to && o.PickupAt > now))
            .OrderBy(o => o.PickupAt)
            .Join(db.Set<Branch>(), o => o.BranchId, b => b.Id, (o, b) => new { o.Id, o.Status, o.PickupAt, o.ReturnAt, o.QuoteValidUntil, b.TimeZoneId })
            .Take(DefaultBatchSize * 10)
            .ToListAsync(ct);
        var ids = orders.Select(o => o.Id).ToList();
        var sent = (await db.Set<OrderReminder>().AsNoTracking().Where(r => ids.Contains(r.OrderId)).ToListAsync(ct))
            .GroupBy(r => r.OrderId)
            .ToDictionary(g => g.Key, g => (IReadOnlySet<ReminderKind>)g.Select(r => r.Kind).ToHashSet());
        return orders
            .Where(o => ReminderPlanner.Due(
                new ReminderCandidate(
                    o.Id, o.Status, o.PickupAt, o.ReturnAt, sent.GetValueOrDefault(o.Id) ?? new HashSet<ReminderKind>(),
                    o.QuoteValidUntil, BranchRules.LocalDate(now, o.TimeZoneId)), now).Count > 0)
            .Select(o => o.Id)
            .Take(BatchSize)
            .ToList();
    }

    private async Task<Outcome> SendForAsync(int orderId, DateTimeOffset now, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var order = await db.Orders().SingleOrDefaultAsync(o => o.Id == orderId, ct);
        if (order is null)
        {
            return Outcome.None;
        }

        var already = (await db.Set<OrderReminder>().Where(r => r.OrderId == orderId).Select(r => r.Kind).ToListAsync(ct)).ToHashSet();
        var zone = await db.Set<Branch>().Where(b => b.Id == order.BranchId).Select(b => b.TimeZoneId).SingleAsync(ct);
        var due = ReminderPlanner.Due(
            new ReminderCandidate(order.Id, order.Status, order.PickupAt, order.ReturnAt, already, order.QuoteValidUntil, BranchRules.LocalDate(now, zone)), now);
        var notices = scope.ServiceProvider.GetRequiredService<IReminderNotices>();
        var outcome = Outcome.None;
        foreach (var kind in due)
        {
            if (!await notices.SendAsync(order, kind, now, ct))
            {
                outcome = Outcome.NoEmail;
                continue;
            }

            db.Set<OrderReminder>().Add(new OrderReminder { OrderId = orderId, Kind = kind, SentAt = now });
            outcome = Outcome.Sent;
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException exception) when (DbErrors.IsUniqueViolation(exception))
        {
            LogRaced(orderId);
            return Outcome.None;
        }

        return outcome;
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Another run sent the reminder for order {OrderId} first.")]
    private partial void LogRaced(int orderId);
}

/// <summary>Runs <see cref="ReminderJob"/> every 15 minutes.</summary>
public sealed partial class ReminderJobService(
    ReminderJob job, TimeProvider time, IConfiguration configuration, ILogger<ReminderJobService> logger) : BackgroundService
{
    public static readonly TimeSpan DefaultInterval = TimeSpan.FromMinutes(15);

    /// <summary>Fifteen minutes unless <c>Reminders:IntervalMinutes</c> says otherwise (the end-to-end test shortens it).</summary>
    private TimeSpan Interval =>
        configuration.GetValue<int?>("Reminders:IntervalMinutes") is > 0 and var minutes ? TimeSpan.FromMinutes(minutes) : DefaultInterval;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, time);
        do
        {
            using var run = TelemetrySetup.Jobs.StartActivity("Send reminders");
            try
            {
                var done = await job.RunAsync(stoppingToken);
                LogRan(done.Sent, done.NoEmail);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogFailed(exception);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Reminders: {Sent} sent, {NoEmail} orders with no email.")]
    private partial void LogRan(int sent, int noEmail);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The reminder job failed; the next run tries again.")]
    private partial void LogFailed(Exception exception);
}
