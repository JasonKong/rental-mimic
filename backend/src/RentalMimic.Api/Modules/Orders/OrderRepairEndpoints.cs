using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Modules.Catalogue;

namespace RentalMimic.Api.Modules.Orders;

public static class OrderRepairEndpoints
{
    public static RouteGroupBuilder MapOrderRepairs(this RouteGroupBuilder api)
    {
        api.MapGroup("/orders").WithTags("Orders")
            .MapGet("/{id:int}/repairs", GetAsync)
            .WithName("ListOrderRepairs")
            .ProducesProblem(StatusCodes.Status404NotFound);
        return api;
    }

    /// <summary>The repairs the order's check-in opened (M20), oldest first, for anyone who may see the order.</summary>
    private static async Task<Results<Ok<List<RepairResponse>>, ProblemHttpResult>> GetAsync(
        int id, AppDbContext db, IAuthorizationService authorization, ClaimsPrincipal user, TimeProvider time, CancellationToken ct)
    {
        if (await OrderViews.LoadAsync(db, id, authorization, user, ct, tracked: false) is null)
        {
            return ApiProblem.NotFound("The order");
        }

        var rows = await RepairViews.Query(db).Where(r => r.Repair.OrderId == id)
            .OrderBy(r => r.Repair.OpenedAt).ThenBy(r => r.Repair.Id)
            .ToListAsync(ct);
        var now = time.GetUtcNow();
        return TypedResults.Ok(rows.Select(r => RepairViews.ToResponse(r, now)).ToList());
    }
}
