using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Infrastructure.Telemetry;
using RentalMimic.Api.Modules.Orders;

namespace RentalMimic.Api.Modules.Payments;

/// <summary>
/// What the deposit job tells a customer, through the module that writes to customers: the Shop
/// module implements it, since the Payments module does not call the Shop module.
/// </summary>
public interface IDepositNotices
{
    /// <summary>Queues the email for an order the job cancelled, inside the job's transaction.</summary>
    Task OrderCancelledAsync(Order order, int loginId, DateTimeOffset now, CancellationToken ct);
}

/// <summary>What one run of the deposit job did.</summary>
public sealed record DepositJobRun(int Cancelled, int FoundPaid, int RefundsStarted, int Refunded, int RefundsFailed);

/// <summary>
/// The deposit job (M14), run every minute by <see cref="DepositJobService"/>.
/// <list type="number">
/// <item>A deposit still pending at its time has its session closed at the provider, so it can no
/// longer be paid, and read: one paid at the last moment is recorded as paid. Otherwise its order
/// is cancelled as the login that placed it, through <see cref="IOrderBooking.CancelAsync"/>,
/// which releases its units, the customer is emailed, and the deposit is <c>Expired</c>. A provider
/// that cannot be reached leaves the deposit for the next run.</item>
/// <item>A paid deposit whose order is cancelled, online or by staff, starts its refund.</item>
/// <item>A refund that is due is asked of the provider, with the provider's payment ID as the
/// idempotency key. A refund that fails is tried again later, and after 10 tries it is
/// <c>RefundFailed</c>, for staff to sort out.</item>
/// </list>
/// Each deposit is handled in its own scope and transaction; one that changes at the same time,
/// such as by the webhook, is left for the next run.
/// </summary>
public sealed partial class DepositJob(IServiceScopeFactory scopes, TimeProvider time, ILogger<DepositJob> logger)
{
    public const int BatchSize = 20;

    public async Task<DepositJobRun> RunAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var (cancelled, foundPaid, refunded, failed) = (0, 0, 0, 0);
        foreach (var id in await IdsAsync(db => db.Payments().Where(p => p.Status == PaymentStatus.Pending && p.PayBy <= now).OrderBy(p => p.PayBy), ct))
        {
            switch (await GuardedAsync(id, () => CloseUnpaidAsync(id, now, ct)))
            {
                case Closed.Cancelled:
                    cancelled++;
                    break;
                case Closed.FoundPaid:
                    foundPaid++;
                    break;
            }
        }

        var started = await StartRefundsAsync(now, ct);
        foreach (var id in await IdsAsync(
            db => db.Payments()
                .Where(p => p.Status == PaymentStatus.Refunding && p.NextRefundAt != null && p.NextRefundAt <= now)
                .OrderBy(p => p.NextRefundAt),
            ct))
        {
            switch (await GuardedAsync(id, () => RefundAsync(id, now, ct)))
            {
                case Refund.Refunded:
                    refunded++;
                    break;
                case Refund.GaveUp:
                    failed++;
                    break;
            }
        }

        return new DepositJobRun(cancelled, foundPaid, started, refunded, failed);
    }

    private enum Closed
    {
        None,
        Skipped,
        FoundPaid,
        Expired,
        Cancelled,
    }

    private enum Refund
    {
        None,
        Refunded,
        Waiting,
        TryAgain,
        GaveUp,
    }

    private async Task<List<int>> IdsAsync(Func<AppDbContext, IQueryable<Payment>> query, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await query(db).AsNoTracking().Select(p => p.Id).Take(BatchSize).ToListAsync(ct);
    }

    /// <summary>Runs one deposit's step; a deposit changed at the same time is left for the next run.</summary>
    private async Task<T> GuardedAsync<T>(int paymentId, Func<Task<T>> step)
        where T : struct, Enum
    {
        try
        {
            return await step();
        }
        catch (DbUpdateConcurrencyException)
        {
            LogChangedMeanwhile(paymentId);
            return default;
        }
    }

    private async Task<Closed> CloseUnpaidAsync(int paymentId, DateTimeOffset now, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<AppDbContext>();
        var pending = await db.Payments().AsNoTracking().SingleAsync(p => p.Id == paymentId, ct);
        if (pending.Status != PaymentStatus.Pending)
        {
            return Closed.None;
        }

        // Closed at the provider first, so it cannot be paid while the order is cancelled, then read.
        CheckoutSession? session = null;
        if (pending.SessionId is { } sessionId)
        {
            try
            {
                session = await services.GetRequiredService<PaymentGateways>().For(pending.Provider).ExpireSessionAsync(sessionId, ct);
            }
            catch (PaymentGatewayException exception)
            {
                LogProviderUnreachable(exception, paymentId);
                return Closed.Skipped;
            }
        }

        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var payment = await db.Payments().SingleAsync(p => p.Id == paymentId, ct);
            if (payment.Status != PaymentStatus.Pending)
            {
                // The provider's event got here first.
                return Closed.None;
            }

            if (session is { Paid: true } && session.Amount == payment.Amount && session.Currency == payment.Currency)
            {
                await DepositChanges.MarkPaidAsync(
                    db, payment, session.PaymentIntentId, now, "The payment was found paid when its time to pay ran out.", ct);
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                return Closed.FoundPaid;
            }

            var order = await db.Orders().Include(o => o.Lines).ThenInclude(l => l.Assets).AsSplitQuery().SingleAsync(o => o.Id == payment.OrderId, ct);
            payment.Status = PaymentStatus.Expired;
            payment.CheckoutUrl = null;
            var closed = Closed.Expired;
            if (order.Status is OrderStatus.Quote or OrderStatus.Reserved && (payment.CreatedBy ?? order.CreatedBy) is { } loginId)
            {
                services.GetRequiredService<HttpCurrentUser>().ActFor(loginId);
                await services.GetRequiredService<IOrderBooking>().CancelAsync(order, DepositRule.NotPaidInTime, now, ct);
                await db.SaveChangesAsync(ct);
                await services.GetRequiredService<IDepositNotices>().OrderCancelledAsync(order, loginId, now, ct);
                closed = Closed.Cancelled;
            }

            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return closed;
        });
    }

    /// <summary>Paid deposits of cancelled orders become <c>Refunding</c>, due now; how many.</summary>
    private async Task<int> StartRefundsAsync(DateTimeOffset now, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Payments()
            .Where(p => p.Status == PaymentStatus.Paid && db.Orders().Any(o => o.Id == p.OrderId && o.Status == OrderStatus.Cancelled))
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(p => p.Status, PaymentStatus.Refunding)
                    .SetProperty(p => p.NextRefundAt, now)
                    .SetProperty(p => p.RefundAttempts, 0)
                    .SetProperty(p => p.LastError, (string?)null)
                    .SetProperty(p => p.UpdatedAt, now)
                    .SetProperty(p => p.UpdatedBy, (int?)null),
                ct);
    }

    private async Task<Refund> RefundAsync(int paymentId, DateTimeOffset now, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<AppDbContext>();
        var payment = await db.Payments().SingleAsync(p => p.Id == paymentId, ct);
        if (payment.Status != PaymentStatus.Refunding || payment.NextRefundAt is null || payment.NextRefundAt > now)
        {
            return Refund.None;
        }

        Refund outcome;
        try
        {
            var intent = payment.PaymentIntentId ?? throw new PaymentGatewayException("The payment has no provider's payment ID to refund.");
            var result = await services.GetRequiredService<PaymentGateways>().For(payment.Provider).RefundAsync(intent, $"refund-{intent}", ct);
            switch (result.Status)
            {
                case "succeeded":
                    await DepositChanges.MarkRefundedAsync(db, payment, now, "Refunded because the order was cancelled.", ct);
                    outcome = Refund.Refunded;
                    break;
                case "pending" or "requires_action":
                    // The provider has it; its charge.refunded event confirms it.
                    payment.NextRefundAt = null;
                    payment.LastError = null;
                    outcome = Refund.Waiting;
                    break;
                default:
                    outcome = Failed(payment, $"The provider answered {result.Status}.", now);
                    break;
            }
        }
        catch (PaymentGatewayException exception)
        {
            outcome = Failed(payment, exception.Message, now);
        }

        await db.SaveChangesAsync(ct);
        return outcome;
    }

    private Refund Failed(Payment payment, string error, DateTimeOffset now)
    {
        payment.RefundAttempts++;
        payment.LastError = error.Length <= PaymentConfiguration.MaxErrorLength ? error : error[..PaymentConfiguration.MaxErrorLength];
        if (payment.RefundAttempts >= DepositRule.MaxRefundAttempts)
        {
            payment.Status = PaymentStatus.RefundFailed;
            payment.NextRefundAt = null;
            LogRefundGaveUp(payment.Id, payment.RefundAttempts);
            return Refund.GaveUp;
        }

        payment.NextRefundAt = now + DepositRule.RefundRetryAfter(payment.RefundAttempts);
        LogRefundFailed(payment.Id, payment.RefundAttempts, error);
        return Refund.TryAgain;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The payment provider could not close the session of payment {PaymentId}; the next run tries again.")]
    private partial void LogProviderUnreachable(Exception exception, int paymentId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Payment {PaymentId} changed while the deposit job worked on it; the next run looks again.")]
    private partial void LogChangedMeanwhile(int paymentId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Refund of payment {PaymentId} failed, try {Attempts}: {Error} It is tried again later.")]
    private partial void LogRefundFailed(int paymentId, int attempts, string error);

    [LoggerMessage(Level = LogLevel.Error, Message = "Gave up refunding payment {PaymentId} after {Attempts} tries; staff must sort it out.")]
    private partial void LogRefundGaveUp(int paymentId, int attempts);
}

/// <summary>Runs <see cref="DepositJob"/> once a minute.</summary>
public sealed partial class DepositJobService(DepositJob job, TimeProvider time, ILogger<DepositJobService> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, time);
        do
        {
            using var run = TelemetrySetup.Jobs.StartActivity("Close unpaid deposits and refund");
            try
            {
                var done = await job.RunAsync(stoppingToken);
                LogRan(done.Cancelled, done.FoundPaid, done.RefundsStarted, done.Refunded, done.RefundsFailed);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogFailed(exception);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Deposits: {Cancelled} orders cancelled, {FoundPaid} found paid, {Started} refunds started, {Refunded} refunded, {Failed} gave up.")]
    private partial void LogRan(int cancelled, int foundPaid, int started, int refunded, int failed);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The deposit job failed; the next run tries again.")]
    private partial void LogFailed(Exception exception);
}
