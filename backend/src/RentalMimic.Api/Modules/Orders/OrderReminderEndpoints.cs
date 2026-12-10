using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Customers;

namespace RentalMimic.Api.Modules.Orders;

/// <summary>A reminder that was sent for an order, at the branch's offset like the order's own times.</summary>
public sealed record SentReminder(ReminderKind Kind, DateTimeOffset SentAt);

/// <summary>What staff see about an order's reminders (M19).</summary>
public sealed record OrderReminders(bool BranchRemindersEnabled, bool CustomerHasEmail, IReadOnlyList<SentReminder> Sent);

public static class OrderReminderEndpoints
{
    public static RouteGroupBuilder MapOrderReminders(this RouteGroupBuilder api)
    {
        api.MapGroup("/orders").WithTags("Orders")
            .MapGet("/{id:int}/reminders", GetAsync)
            .WithName("GetOrderReminders")
            .ProducesProblem(StatusCodes.Status404NotFound);
        return api;
    }

    /// <summary>The reminders sent for the order, whether its branch sends them, and whether the customer has an email to send them to.</summary>
    private static async Task<Results<Ok<OrderReminders>, ProblemHttpResult>> GetAsync(
        int id, AppDbContext db, IAuthorizationService authorization, ClaimsPrincipal user, CancellationToken ct)
    {
        if (await OrderViews.LoadAsync(db, id, authorization, user, ct, tracked: false) is not var (order, _))
        {
            return ApiProblem.NotFound("The order");
        }

        var branch = await db.Set<Branch>().AsNoTracking().SingleAsync(b => b.Id == order.BranchId, ct);
        var recorded = await db.Set<Customer>().Where(c => c.Id == order.CustomerId).Select(c => c.Email).SingleAsync(ct);
        var hasEmail = !string.IsNullOrWhiteSpace(recorded)
            || await db.Users.AnyAsync(u => u.CustomerId == order.CustomerId && u.Email != null && u.Email != string.Empty, ct);
        var sent = await db.Set<OrderReminder>().AsNoTracking()
            .Where(r => r.OrderId == id)
            .OrderBy(r => r.SentAt).ThenBy(r => r.Id)
            .ToListAsync(ct);
        return TypedResults.Ok(new OrderReminders(
            branch.RemindersEnabled,
            hasEmail,
            [.. sent.Select(r => new SentReminder(r.Kind, BranchTime.AtBranch(r.SentAt, branch.TimeZoneId)))]));
    }
}
