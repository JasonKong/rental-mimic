using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Infrastructure.Idempotency;
using RentalMimic.Api.Infrastructure.OpenApi;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Infrastructure.Validation;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Pricing;

namespace RentalMimic.Api.Modules.Billing;

/// <summary>One more charge for an invoice that billed too little; <c>amount</c> is before tax.</summary>
public sealed record DebitNoteLineRequest(ChargeType Type, string Description, decimal Amount, int? AssetId = null);

public sealed record DebitNoteRequest(string Reason, IReadOnlyList<DebitNoteLineRequest> Lines);

/// <summary>Why the latest credit note is taken back.</summary>
public sealed record ReverseCreditNoteRequest(string Reason);

public sealed class DebitNoteRequestValidator : AbstractValidator<DebitNoteRequest>
{
    public DebitNoteRequestValidator()
    {
        RuleFor(n => n.Reason).NotEmpty().Must(r => r is null || r.Trim().Length > 0).WithMessage("Say why the money is charged.");
        RuleFor(n => n.Reason).MaximumLength(CreditNoteConfiguration.MaxReasonLength)
            .WithMessage($"Use at most {CreditNoteConfiguration.MaxReasonLength} characters.");
        RuleFor(n => n.Lines).NotEmpty().WithMessage("Charge at least one line.");
        RuleForEach(n => n.Lines).NotNull().ChildRules(line =>
        {
            line.RuleFor(l => l.Type).IsInEnum();
            line.RuleFor(l => l.Description).NotEmpty().MaximumLength(OrderChargeConfiguration.MaxDescriptionLength);
            line.RuleFor(l => l.Amount).GreaterThan(0m).LessThanOrEqualTo(SettlementCalculator.MaxCharge)
                .PrecisionScale(9, 2, ignoreTrailingZeros: true).WithMessage("Charge more than 0, with at most two decimal places.");
        });
    }
}

public sealed class ReverseCreditNoteRequestValidator : AbstractValidator<ReverseCreditNoteRequest>
{
    public ReverseCreditNoteRequestValidator()
    {
        RuleFor(n => n.Reason).NotEmpty().Must(r => r is null || r.Trim().Length > 0).WithMessage("Say why the credit note is taken back.");
        RuleFor(n => n.Reason).MaximumLength(CreditNoteConfiguration.MaxReasonLength)
            .WithMessage($"Use at most {CreditNoteConfiguration.MaxReasonLength} characters.");
    }
}

/// <summary>A line of a debit note. <c>type</c> is null on a reversal, whose lines repeat the credit note's.</summary>
public sealed record DebitNoteLine(ChargeType? Type, string Description, int? AssetId, string? AssetTag, Money Net);

/// <summary>A debit note (M22). <c>reversesNumber</c> is the credit note it takes back, if it is a reversal.</summary>
public sealed record DebitNoteResponse(
    int Id,
    string Number,
    string InvoiceNumber,
    string OrderNumber,
    DateTimeOffset IssuedAt,
    string? IssuedByName,
    string Reason,
    string? ReversesNumber,
    string CustomerCode,
    string CustomerName,
    string BranchCode,
    string BranchName,
    decimal TaxRate,
    IReadOnlyList<DebitNoteLine> Lines,
    Money HireNet,
    Money HireTax,
    Money ChargesNet,
    Money ChargesTax,
    Money Total);

/// <summary>An order's debit notes, newest first, with the order's version for the next one.</summary>
public sealed record DebitNotesResponse(IReadOnlyList<DebitNoteResponse> Notes, bool CanIssue, string Version);

/// <summary>Reads the debit notes of an order.</summary>
internal static class DebitNoteViews
{
    /// <summary>
    /// The lines debit notes added to an invoice, in the order they were added: a credit note names
    /// them as charges after the invoice's own. Reversals add none.
    /// </summary>
    public static async Task<List<DebitNoteLine>> AddedLinesAsync(AppDbContext db, int invoiceId, CancellationToken ct) =>
        (await db.DebitNotes().AsNoTracking()
            .Where(n => n.InvoiceId == invoiceId && n.ReversesCreditNoteId == null)
            .OrderBy(n => n.Id)
            .Select(n => n.Lines)
            .ToListAsync(ct))
        .SelectMany(OrderJson.Read<List<DebitNoteLine>>)
        .ToList();

    public static async Task<IReadOnlyList<DebitNoteResponse>> ListAsync(
        AppDbContext db, Invoice invoice, string timeZoneId, bool withIssuer, CancellationToken ct)
    {
        var notes = await (
            from n in db.DebitNotes().AsNoTracking()
            join u in db.Users on n.IssuedBy equals u.Id
            join c in db.CreditNotes() on n.ReversesCreditNoteId equals c.Id into reversed
            from credit in reversed.DefaultIfEmpty()
            where n.InvoiceId == invoice.Id
            orderby n.Id descending
            select new { Note = n, u.DisplayName, Reverses = credit.Number }).ToListAsync(ct);
        return [.. notes.Select(n => ToResponse(n.Note, invoice, withIssuer ? n.DisplayName : null, n.Reverses, timeZoneId))];
    }

    private static DebitNoteResponse ToResponse(DebitNote note, Invoice invoice, string? issuedBy, string? reverses, string timeZoneId)
    {
        Money M(decimal amount) => Money.Of(amount, invoice.Currency);
        return new DebitNoteResponse(
            note.Id,
            note.Number,
            invoice.Number,
            invoice.OrderNumber,
            BranchTime.AtBranch(note.IssuedAt, timeZoneId),
            issuedBy,
            note.Reason,
            reverses,
            invoice.CustomerCode,
            invoice.CustomerName,
            invoice.BranchCode,
            invoice.BranchName,
            invoice.TaxRate,
            OrderJson.Read<List<DebitNoteLine>>(note.Lines),
            M(note.HireNet),
            M(note.HireTax),
            M(note.ChargesNet),
            M(note.ChargesTax),
            M(note.Total));
    }
}

/// <summary>
/// Debit notes (M22): an invoice that billed too little gets one more document, and the latest
/// credit note can be taken back. Both change the order's settlement, as a credit note does.
/// </summary>
public static class DebitNoteEndpoints
{
    public static RouteGroupBuilder MapDebitNotes(this RouteGroupBuilder api)
    {
        var orders = api.MapGroup("/orders").WithTags("Orders");
        orders.MapGet("/{id:int}/debit-notes", ListAsync)
            .WithName("GetOrderDebitNotes")
            .ProducesProblem(StatusCodes.Status404NotFound);
        orders.MapPost("/{id:int}/debit-notes", IssueAsync)
            .WithName("IssueDebitNote")
            .WithValidation<DebitNoteRequest>()
            .WithIdempotency<DebitNoteRequest>()
            .Change();
        orders.MapPost("/{id:int}/credit-notes/{creditNoteId:int}/reversal", ReverseAsync)
            .WithName("ReverseCreditNote")
            .WithValidation<ReverseCreditNoteRequest>()
            .WithIdempotency<ReverseCreditNoteRequest>()
            .Change();
        return api;
    }

    private static RouteHandlerBuilder Change(this RouteHandlerBuilder builder) =>
        builder.WritesETag()
            .RequiresIfMatch()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

    private static async Task<Results<Ok<DebitNotesResponse>, ProblemHttpResult>> ListAsync(
        int id, AppDbContext db, IAuthorizationService authorization, HttpContext http, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (await OrderViews.LoadAsync(db, id, authorization, http.User, ct, tracked: false) is not var (order, branch))
        {
            return OrderEndpoints.NotFound();
        }

        if (await db.Invoices().AsNoTracking().SingleOrDefaultAsync(i => i.OrderId == id, ct) is not { } invoice)
        {
            return InvoiceViews.NotFound();
        }

        ETags.Write(http.Response, order.RowVersion);
        return TypedResults.Ok(new DebitNotesResponse(
            await DebitNoteViews.ListAsync(db, invoice, branch.TimeZoneId, withIssuer: true, ct),
            await authorization.IsAllowedAsync(http.User, branch.Ref, Policies.ManageBranch),
            Convert.ToBase64String(order.RowVersion)));
    }

    /// <summary>Charges more on an invoiced order. Only a region manager of the branch's region or an admin may.</summary>
    private static Task<Results<Ok<SettlementResponse>, ProblemHttpResult, ValidationProblem>> IssueAsync(
        int id, DebitNoteRequest request, SettlementContext context, DebitNoteIssuer issuer, IInvoiceNotices notices,
        IAuthorizationService authorization, IHttpContextAccessor accessor) =>
        context.RunAsync(id, async (order, branch, now) =>
        {
            var (invoice, refused) = await InvoiceForAsync(context, authorization, accessor, order, branch, "debit note");
            if (invoice is null)
            {
                return refused;
            }

            var units = order.Lines.SelectMany(l => l.Assets).Select(a => a.AssetId).ToHashSet();
            var errors = request.Lines
                .Select((line, i) => (line, i))
                .Where(x => x.line.AssetId is { } asset && (x.line.Type != ChargeType.Damage || !units.Contains(asset)))
                .ToDictionary(x => $"lines[{x.i}].assetId", _ => new[] { "Name a unit of this order, on a damage charge." });
            if (errors.Count > 0)
            {
                return ApiProblem.Validation(errors);
            }

            var note = await issuer.IssueAsync(invoice, branch.RegionId, request, context.UserId, now, context.Ct);
            return await RecordAsync(context, notices, order, note, now, OrderEventType.DebitNoteIssued);
        });

    /// <summary>
    /// Takes back the latest credit note of the invoice that is not yet taken back, so that the tax
    /// of the others still adds up.
    /// </summary>
    private static Task<Results<Ok<SettlementResponse>, ProblemHttpResult, ValidationProblem>> ReverseAsync(
        int id, int creditNoteId, ReverseCreditNoteRequest request, SettlementContext context, DebitNoteIssuer issuer, IInvoiceNotices notices,
        IAuthorizationService authorization, IHttpContextAccessor accessor) =>
        context.RunAsync(id, async (order, branch, now) =>
        {
            var (invoice, refused) = await InvoiceForAsync(context, authorization, accessor, order, branch, "reversal");
            if (invoice is null)
            {
                return refused;
            }

            var credit = await context.Db.CreditNotes().AsNoTracking()
                .SingleOrDefaultAsync(c => c.Id == creditNoteId && c.InvoiceId == invoice.Id, context.Ct);
            if (credit is null)
            {
                return ApiProblem.NotFound("The credit note");
            }

            if (await CreditNoteViews.ReversibleAsync(context.Db, invoice.Id, context.Ct) != credit.Id)
            {
                return ApiProblem.Conflict(
                    ErrorCodes.Conflict, "This credit note cannot be taken back.",
                    "Only the latest credit note that has not been taken back can be.");
            }

            var note = await issuer.ReverseAsync(invoice, credit, branch.RegionId, request.Reason.Trim(), context.UserId, now, context.Ct);
            return await RecordAsync(context, notices, order, note, now, OrderEventType.CreditNoteReversed);
        });

    private static async Task<(Invoice? Invoice, IResult? Refused)> InvoiceForAsync(
        SettlementContext context, IAuthorizationService authorization, IHttpContextAccessor accessor, Order order, OrderBranchInfo branch, string what)
    {
        if (!await authorization.IsAllowedAsync(accessor.HttpContext!.User, branch.Ref, Policies.ManageBranch))
        {
            return (null, ApiProblem.Forbidden($"Only a region manager or an admin can issue a {what}."));
        }

        var invoice = await context.Db.Invoices().AsNoTracking().SingleOrDefaultAsync(i => i.OrderId == order.Id, context.Ct);
        return invoice is null
            ? (null, ApiProblem.Conflict(ErrorCodes.InvalidTransition, "The order's status does not allow this.", $"Only an order with an invoice can have a {what}."))
            : (invoice, null);
    }

    private static async Task<IResult?> RecordAsync(
        SettlementContext context, IInvoiceNotices notices, Order order, DebitNote note, DateTimeOffset now, OrderEventType type)
    {
        // Read before the note is added: what the customer owes now, and after it.
        var figures = await SettlementViews.FiguresAsync(context.Db, order, context.Ct);
        var owed = SettlementCalculator.MaxPayment(figures.Balance + note.Total);
        context.Db.DebitNotes().Add(note);
        await notices.DebitNoteIssuedAsync(
            order.CustomerId, order.Number, note.Number, Money.Of(note.Total, order.Currency), note.Reason, Money.Of(owed, order.Currency), context.Ct);
        order.Events.Add(context.Event(type, order, now, new(Amount: Money.Of(note.Total, order.Currency), Reason: note.Reason, Detail: note.Number)));
        return null;
    }
}
