using FluentValidation;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Infrastructure.Idempotency;
using RentalMimic.Api.Infrastructure.Validation;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;

namespace RentalMimic.Api.Modules.Orders;

/// <summary>
/// A unit going out: <c>assetId</c> is the unit allocated to the order, and <c>assetTag</c> the tag
/// on the unit handed over. A different tag swaps that unit for another.
/// </summary>
public sealed record CheckOutUnit(int AssetId, string AssetTag);

/// <summary>Every unit of a reserved order, as it goes out.</summary>
public sealed record CheckOutRequest(IReadOnlyList<CheckOutUnit> Units);

/// <summary>A unit coming back and its condition. A damaged unit needs a note.</summary>
public sealed record CheckInUnit(int AssetId, ReturnCondition Condition, string? Note = null);

/// <summary>Some or all of an order's units still out, as they come back (M8): each once, and at least one.</summary>
public sealed record CheckInRequest(IReadOnlyList<CheckInUnit> Units);

public static class HandoverRules
{
    public const int MaxUnits = OrderRules.MaxLines * OrderRules.MaxQuantity;

    public const int MaxNoteLength = OrderLineAssetConfiguration.MaxReturnNoteLength;

    /// <summary>Tags are read without surrounding spaces and in capitals, as a scanner or a hurried typist may send them.</summary>
    public static string NormalizeTag(string? tag) => (tag ?? string.Empty).Trim().ToUpperInvariant();
}

public sealed class CheckOutRequestValidator : AbstractValidator<CheckOutRequest>
{
    public CheckOutRequestValidator()
    {
        RuleFor(c => c.Units).Must(units => units.Count is >= 1 and <= HandoverRules.MaxUnits)
            .WithMessage($"Send 1 to {HandoverRules.MaxUnits} units.");
        RuleForEach(c => c.Units).ChildRules(unit =>
        {
            unit.RuleFor(u => u.AssetId).GreaterThan(0).WithMessage("Choose a unit.");
            unit.RuleFor(u => u.AssetTag).Must(tag => CatalogueRules.IsAssetTag(HandoverRules.NormalizeTag(tag)))
                .WithMessage("Use three capital letters, a hyphen and four digits, such as EXC-0042.");
        });
        RuleFor(c => c.Units).Custom((units, context) =>
        {
            var assets = new HashSet<int>();
            var tags = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < units.Count; i++)
            {
                if (units[i].AssetId > 0 && !assets.Add(units[i].AssetId))
                {
                    context.AddFailure($"Units[{i}].AssetId", "This unit is already listed.");
                }

                var tag = HandoverRules.NormalizeTag(units[i].AssetTag);
                if (tag.Length > 0 && !tags.Add(tag))
                {
                    context.AddFailure($"Units[{i}].AssetTag", "This tag is already listed.");
                }
            }
        });
    }
}

public sealed class CheckInRequestValidator : AbstractValidator<CheckInRequest>
{
    public CheckInRequestValidator()
    {
        RuleFor(c => c.Units).Must(units => units.Count is >= 1 and <= HandoverRules.MaxUnits)
            .WithMessage($"Send 1 to {HandoverRules.MaxUnits} units.");
        RuleForEach(c => c.Units).ChildRules(unit =>
        {
            unit.RuleFor(u => u.AssetId).GreaterThan(0).WithMessage("Choose a unit.");
            unit.RuleFor(u => u.Condition).IsInEnum().WithMessage("Choose Good or Damaged.");
            unit.RuleFor(u => u.Note).Cascade(CascadeMode.Stop)
                .Must((u, note) => u.Condition != ReturnCondition.Damaged || !string.IsNullOrWhiteSpace(note))
                .WithMessage("Describe the damage.")
                .MaximumLength(HandoverRules.MaxNoteLength).WithMessage($"Use at most {HandoverRules.MaxNoteLength} characters.");
        });
        RuleFor(c => c.Units).Custom((units, context) =>
        {
            var assets = new HashSet<int>();
            for (var i = 0; i < units.Count; i++)
            {
                if (units[i].AssetId > 0 && !assets.Add(units[i].AssetId))
                {
                    context.AddFailure($"Units[{i}].AssetId", "This unit is already listed.");
                }
            }
        });
    }
}

/// <summary>
/// Handing units over and taking them back: check-out, check-in and close. Like every order action,
/// each needs <c>If-Match</c>, accepts <c>Idempotency-Key</c> and writes an event.
/// </summary>
public static class OrderHandoverEndpoints
{
    private sealed record UnitInfo(int Id, string AssetTag, int ProductId, int BranchId, AssetStatus Status);

    public static RouteGroupBuilder MapOrderHandovers(this RouteGroupBuilder api)
    {
        var orders = api.MapGroup("/orders").WithTags("Orders");

        orders.MapPost("/{id:int}/check-out", CheckOutAsync)
            .WithName("CheckOutOrder")
            .WithValidation<CheckOutRequest>()
            .WithIdempotency<CheckOutRequest>()
            .Action();
        orders.MapPost("/{id:int}/check-in", CheckInAsync)
            .WithName("CheckInOrder")
            .WithValidation<CheckInRequest>()
            .WithIdempotency<CheckInRequest>()
            .Action();
        orders.MapPost("/{id:int}/close", CloseAsync)
            .WithName("CloseOrder")
            .WithValidation<CloseOrderRequest>()
            .WithIdempotency<CloseOrderRequest>()
            .Action();

        return api;
    }

    /// <summary>
    /// Hands over every unit of a reserved order, from its pickup date. Staff send the tag of each
    /// unit that goes out. The allocated tag confirms the unit; another tag swaps in that unit,
    /// which must be the same product, at the branch, in service and free for the order's period.
    /// A unit under repair or retired must be swapped. Records the actual pickup.
    /// </summary>
    private static Task<Results<Ok<OrderResponse>, ProblemHttpResult, ValidationProblem>> CheckOutAsync(
        int id, CheckOutRequest request, OrderActionContext context) =>
        context.RunAsync(id, OrderAction.CheckOut, async (order, branch, now) =>
        {
            var lineOf = order.Lines.SelectMany(l => l.Assets.Select(a => (a.AssetId, Line: l))).ToDictionary(u => u.AssetId, u => u.Line);
            var tags = request.Units.Select(u => HandoverRules.NormalizeTag(u.AssetTag)).ToList();
            var allocatedIds = lineOf.Keys.ToList();
            var assets = await context.Db.Assets()
                .Where(a => allocatedIds.Contains(a.Id) || tags.Contains(a.AssetTag))
                .Select(a => new UnitInfo(a.Id, a.AssetTag, a.ProductId, a.BranchId, a.Status))
                .ToListAsync(context.Ct);
            var byId = assets.ToDictionary(a => a.Id);
            if (CoverageErrors(allocatedIds, [.. request.Units.Select(u => u.AssetId)], byId, "Check out") is { } coverage)
            {
                return ApiProblem.Validation(coverage);
            }

            var productIds = assets.Select(a => a.ProductId).Distinct().ToList();
            var skus = await context.Db.Products().Where(p => productIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Sku, context.Ct);
            var byTag = assets.ToDictionary(a => a.AssetTag, StringComparer.Ordinal);
            var errors = new Dictionary<string, string[]>();
            var scanned = new List<(OrderLine Line, UnitInfo Asset, int Index)>();
            for (var i = 0; i < request.Units.Count; i++)
            {
                var line = lineOf[request.Units[i].AssetId];
                var field = $"units[{i}].assetTag";
                if (!byTag.TryGetValue(tags[i], out var asset))
                {
                    errors[field] = ["No asset has this tag."];
                }
                else if (asset.ProductId != line.ProductId)
                {
                    errors[field] = [$"{asset.AssetTag} is not a unit of {skus[line.ProductId]}."];
                }
                else if (asset.BranchId != branch.Id)
                {
                    errors[field] = [$"{asset.AssetTag} is at another branch."];
                }
                else if (asset.Status != AssetStatus.InService)
                {
                    errors[field] = [$"{asset.AssetTag} is {Describe(asset.Status)}; swap in another unit."];
                }
                else
                {
                    scanned.Add((line, asset, i));
                }
            }

            if (errors.Count > 0)
            {
                return ApiProblem.Validation(errors);
            }

            var swaps = new List<UnitSwap>();
            foreach (var line in order.Lines.OrderBy(l => l.Id))
            {
                var going = scanned.Where(s => s.Line == line).ToList();
                var goingIds = going.Select(s => s.Asset.Id).ToHashSet();
                var swappedOut = line.Assets.Where(a => !goingIds.Contains(a.AssetId))
                    .OrderBy(a => byId[a.AssetId].AssetTag, StringComparer.Ordinal)
                    .ToList();
                var swappedIn = going.Where(s => line.Assets.All(a => a.AssetId != s.Asset.Id)).ToList();
                if (swappedOut.Count == 0)
                {
                    continue;
                }

                await context.Availability.ReleaseBookingsAsync([.. swappedOut.Select(a => a.BookingId)], context.Ct);
                foreach (var unit in swappedOut)
                {
                    line.Assets.Remove(unit);
                }

                foreach (var (unit, (_, asset, index)) in swappedOut.Zip(swappedIn))
                {
                    var result = await context.Availability.AllocateAsync(
                        new AllocationRequest(branch.Id, line.ProductId, 1, order.PickupAt, order.ReturnAt)
                        {
                            Preferred = [asset.Id],
                            PreferredOnly = true,
                            OrderLineId = line.Id,
                        },
                        BookingKind.Order,
                        context.Ct);
                    if (result is AllocationResult.Allocated allocated)
                    {
                        line.Assets.Add(new OrderLineAsset { AssetId = asset.Id, BookingId = allocated.Assets[0].BookingId });
                        swaps.Add(new UnitSwap(byId[unit.AssetId].AssetTag, asset.AssetTag));
                    }
                    else
                    {
                        errors[$"units[{index}].assetTag"] = [$"{asset.AssetTag} is not free for this order's period."];
                    }
                }
            }

            if (errors.Count > 0)
            {
                return ApiProblem.Validation(errors);
            }

            foreach (var unit in order.Lines.SelectMany(l => l.Assets))
            {
                unit.PickedUpAt = now;
            }

            order.ActualPickupAt = now;
            order.Status = OrderStatus.OnRent;
            order.Events.Add(context.Event(
                OrderEventType.CheckedOut,
                OrderStatus.Reserved,
                OrderStatus.OnRent,
                now,
                new(Units: await OrderActionEndpoints.TagsAsync(context, order), Swaps: swaps.Count == 0 ? null : swaps)));
            return null;
        });

    /// <summary>
    /// Takes back some or all of the units still out on an order on rent, each with its condition,
    /// and ends their bookings now. The order stays on rent while units are out; with the last
    /// ones it is returned, and its actual return is now. Each unit is priced from the actual
    /// pickup to its own return with the rates the order was last priced with; units still out
    /// are priced to the planned return, or to now once that has passed, until they come back. A
    /// damaged unit goes under repair.
    /// </summary>
    private static Task<Results<Ok<OrderResponse>, ProblemHttpResult, ValidationProblem>> CheckInAsync(
        int id, CheckInRequest request, OrderActionContext context) =>
        context.RunAsync(id, OrderAction.CheckIn, async (order, branch, now) =>
        {
            var pickedUpAt = order.ActualPickupAt ?? throw new InvalidOperationException("An order on rent has been picked up.");
            if (now <= pickedUpAt)
            {
                return ApiProblem.Conflict(ErrorCodes.InvalidTransition, "The order's status does not allow this.", "Check in after the check-out time.");
            }

            var units = order.Lines.SelectMany(l => l.Assets).ToList();
            var unitIds = units.Select(u => u.AssetId).ToList();
            var byId = await context.Db.Assets()
                .Where(a => unitIds.Contains(a.Id))
                .Select(a => new UnitInfo(a.Id, a.AssetTag, a.ProductId, a.BranchId, a.Status))
                .ToDictionaryAsync(a => a.Id, context.Ct);
            var errors = new Dictionary<string, string[]>();
            for (var i = 0; i < request.Units.Count; i++)
            {
                var unit = units.SingleOrDefault(u => u.AssetId == request.Units[i].AssetId);
                if (unit is null)
                {
                    errors[$"units[{i}].assetId"] = ["This unit is not on the order."];
                }
                else if (unit.ReturnedAt is not null)
                {
                    errors[$"units[{i}].assetId"] = [$"{byId[unit.AssetId].AssetTag} is already back."];
                }
            }

            if (errors.Count > 0)
            {
                return ApiProblem.Validation(errors);
            }

            var sent = request.Units.ToDictionary(u => u.AssetId);
            var back = units.Where(u => sent.ContainsKey(u.AssetId)).ToList();
            foreach (var unit in back)
            {
                unit.ReturnedAt = now;
                unit.ReturnCondition = sent[unit.AssetId].Condition;
                unit.ReturnNote = OrderEndpoints.NotesOf(sent[unit.AssetId].Note);
            }

            var stillOut = units.Any(u => u.ReturnedAt is null);
            var to = ((OrderTransition.Allowed)OrderStateMachine.Decide(
                order.Status, OrderAction.CheckIn, OrderViews.DatesOf(order, branch, now), stillOut)).To;

            // Together, as the database requires: the services below save the order along the way.
            if (!stillOut)
            {
                order.ActualReturnAt = now;
            }

            order.Status = to;
            OrderPricing.PriceByReturn(order, branch.TimeZoneId, now);
            await context.Availability.EndBookingsAsync([.. back.Select(u => u.BookingId)], now, context.Ct);

            var damaged = back.Where(u => u.ReturnCondition == ReturnCondition.Damaged).ToList();
            await context.Repairs.SendForRepairAsync(
                [.. damaged.Select(u => new AssetRepair(u.AssetId, $"Returned damaged on {order.Number}: {u.ReturnNote}", order.Id))], context.Ct);

            IReadOnlyList<string>? damagedTags = damaged.Count == 0
                ? null
                : [.. damaged.Select(u => byId[u.AssetId].AssetTag).Order(StringComparer.Ordinal)];
            order.Events.Add(context.Event(
                OrderEventType.CheckedIn,
                OrderStatus.OnRent,
                to,
                now,
                new(Total: OrderPricing.TotalOf(order), Units: [.. back.Select(u => byId[u.AssetId].AssetTag).Order(StringComparer.Ordinal)], Damaged: damagedTags)));
            return null;
        });

    /// <summary>
    /// Closes a returned order whose balance is zero, or, with <c>writeOff</c>, one that still owes
    /// money, if the user may write that off (M16). The Billing module makes the invoice in the
    /// same transaction; the order's totals are final.
    /// </summary>
    private static Task<Results<Ok<OrderResponse>, ProblemHttpResult, ValidationProblem>> CloseAsync(
        int id, CloseOrderRequest? request, OrderActionContext context) =>
        context.RunAsync(id, OrderAction.Close, async (order, branch, now) =>
        {
            if (await context.Settlement.SettleAsync(order, branch, request?.WriteOff?.Reason.Trim(), now, context.Ct) is { } problem)
            {
                return problem;
            }

            order.Status = OrderStatus.Closed;
            order.Events.Add(context.Event(
                OrderEventType.Closed, OrderStatus.Returned, OrderStatus.Closed, now, new(Total: OrderPricing.TotalOf(order))));
            return null;
        });

    /// <summary>
    /// Field errors when the units sent are not exactly the order's units: one that is not on the
    /// order, or one of the order's that is missing.
    /// </summary>
    private static Dictionary<string, string[]>? CoverageErrors(
        IReadOnlyCollection<int> onOrder, IReadOnlyList<int> sent, IReadOnlyDictionary<int, UnitInfo> assets, string verb)
    {
        var errors = new Dictionary<string, string[]>();
        for (var i = 0; i < sent.Count; i++)
        {
            if (!onOrder.Contains(sent[i]))
            {
                errors[$"units[{i}].assetId"] = ["This unit is not on the order."];
            }
        }

        var missing = onOrder.Except(sent).Select(id => assets[id].AssetTag).Order(StringComparer.Ordinal).ToList();
        if (missing.Count > 0)
        {
            errors["units"] = [$"{verb} every unit: {string.Join(", ", missing)} {(missing.Count == 1 ? "is" : "are")} missing."];
        }

        return errors.Count == 0 ? null : errors;
    }

    private static string Describe(AssetStatus status) => status == AssetStatus.UnderRepair ? "under repair" : "retired";
}
