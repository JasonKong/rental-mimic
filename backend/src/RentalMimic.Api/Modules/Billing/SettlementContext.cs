using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Modules.Orders;

namespace RentalMimic.Api.Modules.Billing;

/// <summary>
/// How a change to an order's settlement runs, as an order action does: in one transaction,
/// retried as a whole after a transient failure, on an order in the user's scope (else 404) whose
/// version the request sent in <c>If-Match</c> (428, 412). The order gets a new version, even when
/// only an event and a charge are new.
/// </summary>
internal sealed class SettlementContext(
    AppDbContext db,
    IAuthorizationService authorization,
    ICurrentUser currentUser,
    TimeProvider time,
    IHttpContextAccessor accessor)
{
    private HttpContext Http => accessor.HttpContext ?? throw new InvalidOperationException("Settlement changes run in a request.");

    internal AppDbContext Db => db;

    internal CancellationToken Ct => Http.RequestAborted;

    internal int UserId => currentUser.UserId ?? throw new InvalidOperationException("A settlement change needs a signed-in user.");

    internal OrderEvent Event(OrderEventType type, Order order, DateTimeOffset at, OrderEventData? data) =>
        OrderEndpoints.Event(type, order.Status, order.Status, at, currentUser, data);

    internal Task<Results<Ok<SettlementResponse>, ProblemHttpResult, ValidationProblem>> RunAsync(
        int id, Func<Order, OrderBranchInfo, DateTimeOffset, Task<IResult?>> act) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<Results<Ok<SettlementResponse>, ProblemHttpResult, ValidationProblem>>(async () =>
        {
            var http = Http;
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            if (await OrderViews.LoadAsync(db, id, authorization, http.User, Ct) is not var (order, branch))
            {
                return OrderEndpoints.NotFound();
            }

            if (ETags.CheckIfMatch(http.Request, order.RowVersion) is { } versionProblem)
            {
                return versionProblem;
            }

            switch (await act(order, branch, time.GetUtcNow()))
            {
                case ProblemHttpResult problem:
                    return problem;
                case ValidationProblem validation:
                    return validation;
                case null:
                    break;
                default:
                    throw new InvalidOperationException("A settlement change answers with a problem or nothing.");
            }

            db.Entry(order).Property(o => o.UpdatedAt).IsModified = true;
            await db.SaveChangesAsync(Ct);
            await transaction.CommitAsync(Ct);
            ETags.Write(http.Response, order.RowVersion);
            return TypedResults.Ok(await SettlementViews.BuildAsync(
                db, order, branch, await authorization.IsAllowedAsync(http.User, branch.Ref, Policies.ManageBranch), Ct));
        });
}
