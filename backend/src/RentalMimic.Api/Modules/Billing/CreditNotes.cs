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

public sealed record CreditNoteLineRequest(CreditLineKind Kind, int Index, decimal Amount);

/// <summary>Takes back part of an order's invoice. <c>amount</c> is a net amount of the line.</summary>
public sealed record CreditNoteRequest(string Reason, IReadOnlyList<CreditNoteLineRequest> Lines);

public sealed class CreditNoteRequestValidator : AbstractValidator<CreditNoteRequest>
{
    public CreditNoteRequestValidator()
    {
        RuleFor(n => n.Reason).NotEmpty().Must(r => r is null || r.Trim().Length > 0).WithMessage("Say why the money is taken back.");
        RuleFor(n => n.Reason).MaximumLength(CreditNoteConfiguration.MaxReasonLength)
            .WithMessage($"Use at most {CreditNoteConfiguration.MaxReasonLength} characters.");
        RuleFor(n => n.Lines).NotEmpty().WithMessage("Credit at least one line.");
        RuleForEach(n => n.Lines).NotNull().ChildRules(line => line.RuleFor(l => l.Kind).IsInEnum());
    }
}

/// <summary>A line a credit note took back, as it copied it. <c>Net</c> is before tax.</summary>
public sealed record CreditNoteLine(CreditLineKind Kind, int Index, string Description, Money Net);

/// <summary>
/// A credit note (M21). <c>issuedAt</c> is an instant at the branch's offset; <c>reversedByNumber</c>
/// is the debit note that took it back (M22), if any.
/// </summary>
public sealed record CreditNoteResponse(
    int Id,
    string Number,
    string InvoiceNumber,
    string OrderNumber,
    DateTimeOffset IssuedAt,
    string? IssuedByName,
    string Reason,
    string CustomerCode,
    string CustomerName,
    string BranchCode,
    string BranchName,
    decimal TaxRate,
    IReadOnlyList<CreditNoteLine> Lines,
    Money HireNet,
    Money HireTax,
    Money ChargesNet,
    Money ChargesTax,
    Money Total,
    string? ReversedByNumber);

/// <summary>A line of the invoice and what is left to credit of it, before tax.</summary>
public sealed record CreditableLine(CreditLineKind Kind, int Index, string Description, Money Net, Money Credited, Money Remaining);

/// <summary>
/// An order's credit notes, newest first, and what is left to credit. <c>version</c> is the
/// order's, for the <c>If-Match</c> of the next one; <c>reversibleId</c> is the credit note that can be
/// taken back now, for those who may.
/// </summary>
public sealed record CreditNotesResponse(
    IReadOnlyList<CreditNoteResponse> Notes, IReadOnlyList<CreditableLine> Lines, bool CanIssue, int? ReversibleId, string Version);

/// <summary>Reads the credit notes of an order.</summary>
internal static class CreditNoteViews
{
    /// <summary>The lines of an invoice, with what is credited of each so far.</summary>
    public static async Task<(CreditInput Input, List<(CreditLineKind Kind, int Index, string Description)> Lines)> InputAsync(
        AppDbContext db, Invoice invoice, CancellationToken ct)
    {
        var hire = OrderJson.Read<List<InvoiceLine>>(invoice.Lines);
        var charges = OrderJson.Read<List<InvoiceCharge>>(invoice.ChargeLines)
            .Select(c => (c.Description, c.AssetTag, c.Net))
            .Concat((await DebitNoteViews.AddedLinesAsync(db, invoice.Id, ct)).Select(l => (l.Description, l.AssetTag, l.Net)))
            .ToList();
        var credited = (await Standing(db, invoice.Id).Select(n => n.Lines).ToListAsync(ct))
            .SelectMany(OrderJson.Read<List<CreditNoteLine>>)
            .GroupBy(l => (l.Kind, l.Index))
            .ToDictionary(g => g.Key, g => g.Sum(l => Amounts.ParseOrNull(l.Net.Amount)!.Value));
        var input = new CreditInput(
            invoice.TaxRate,
            [.. hire.Select(l => Amounts.ParseOrNull(l.Net.Amount)!.Value)],
            [.. charges.Select(c => Amounts.ParseOrNull(c.Net.Amount)!.Value)],
            [.. hire.Select((_, i) => credited.GetValueOrDefault((CreditLineKind.Hire, i)))],
            [.. charges.Select((_, i) => credited.GetValueOrDefault((CreditLineKind.Charge, i)))]);
        return (input,
        [
            .. hire.Select((l, i) => (CreditLineKind.Hire, i, $"{l.Sku} {l.Name}")),
            .. charges.Select((c, i) => (CreditLineKind.Charge, i, c.AssetTag is null ? c.Description : $"{c.Description} ({c.AssetTag})")),
        ]);
    }

    /// <summary>The invoice's credit notes that have not been taken back: the ones that still count.</summary>
    public static IQueryable<CreditNote> Standing(AppDbContext db, int invoiceId) =>
        db.CreditNotes().AsNoTracking().Where(n => n.InvoiceId == invoiceId && !db.DebitNotes().Any(d => d.ReversesCreditNoteId == n.Id));

    /// <summary>The credit note that can be taken back now: the latest that still counts.</summary>
    public static async Task<int?> ReversibleAsync(AppDbContext db, int invoiceId, CancellationToken ct) =>
        await Standing(db, invoiceId).OrderByDescending(n => n.Id).Select(n => (int?)n.Id).FirstOrDefaultAsync(ct);

    public static async Task<CreditNotesResponse> BuildAsync(
        AppDbContext db, Invoice invoice, Order order, OrderBranchInfo branch, bool canIssue, CancellationToken ct)
    {
        var (input, lines) = await InputAsync(db, invoice, ct);
        var notes = await (
            from n in db.CreditNotes().AsNoTracking()
            join u in db.Users on n.IssuedBy equals u.Id
            where n.OrderId == order.Id
            orderby n.Id descending
            select new { Note = n, u.DisplayName }).ToListAsync(ct);
        Money M(decimal amount) => Money.Of(amount, invoice.Currency);
        var creditable = lines.Select(l =>
        {
            var hire = l.Kind == CreditLineKind.Hire;
            var net = (hire ? input.HireNets : input.ChargeNets)[l.Index];
            var credited = (hire ? input.HireCredited : input.ChargeCredited)[l.Index];
            return new CreditableLine(l.Kind, l.Index, l.Description, M(net), M(credited), M(net - credited));
        }).ToList();
        var reversals = await ReversalsAsync(db, invoice.Id, ct);
        return new CreditNotesResponse(
            [.. notes.Select(n => ToResponse(n.Note, invoice, n.DisplayName, branch.TimeZoneId, reversals.GetValueOrDefault(n.Note.Id)))],
            creditable,
            canIssue && creditable.Any(l => l.Remaining.Amount != Amounts.Format(0m)),
            canIssue ? await ReversibleAsync(db, invoice.Id, ct) : null,
            Convert.ToBase64String(order.RowVersion));
    }

    /// <summary>An order's credit notes as its customer sees them, newest first, without who issued them.</summary>
    public static async Task<IReadOnlyList<CreditNoteResponse>?> ForCustomerAsync(AppDbContext db, int orderId, string timeZoneId, CancellationToken ct)
    {
        if (await db.Invoices().AsNoTracking().SingleOrDefaultAsync(i => i.OrderId == orderId, ct) is not { } invoice)
        {
            return null;
        }

        var notes = await db.CreditNotes().AsNoTracking().Where(n => n.OrderId == orderId).OrderByDescending(n => n.Id).ToListAsync(ct);
        var reversals = await ReversalsAsync(db, invoice.Id, ct);
        return [.. notes.Select(n => ToResponse(n, invoice, null, timeZoneId, reversals.GetValueOrDefault(n.Id)))];
    }

    /// <summary>The number of the debit note that took back each reversed credit note.</summary>
    private static Task<Dictionary<int, string>> ReversalsAsync(AppDbContext db, int invoiceId, CancellationToken ct) =>
        db.DebitNotes().AsNoTracking()
            .Where(d => d.InvoiceId == invoiceId && d.ReversesCreditNoteId != null)
            .ToDictionaryAsync(d => d.ReversesCreditNoteId!.Value, d => d.Number, ct);

    public static CreditNoteResponse ToResponse(CreditNote note, Invoice invoice, string? issuedBy, string timeZoneId, string? reversedBy)
    {
        Money M(decimal amount) => Money.Of(amount, invoice.Currency);
        return new CreditNoteResponse(
            note.Id,
            note.Number,
            invoice.Number,
            invoice.OrderNumber,
            BranchTime.AtBranch(note.IssuedAt, timeZoneId),
            issuedBy,
            note.Reason,
            invoice.CustomerCode,
            invoice.CustomerName,
            invoice.BranchCode,
            invoice.BranchName,
            invoice.TaxRate,
            OrderJson.Read<List<CreditNoteLine>>(note.Lines),
            M(note.HireNet),
            M(note.HireTax),
            M(note.ChargesNet),
            M(note.ChargesTax),
            M(note.Total),
            reversedBy);
    }
}

/// <summary>
/// Credit notes (M21): <c>GET</c> and <c>POST /api/orders/{id}/credit-notes</c>. Issuing one is a
/// change to the order's settlement: it needs <c>If-Match</c>, writes an event and gives the order
/// a new version, so two made at once cannot take the same remainder.
/// </summary>
public static class CreditNoteEndpoints
{
    public static RouteGroupBuilder MapCreditNotes(this RouteGroupBuilder api)
    {
        var orders = api.MapGroup("/orders").WithTags("Orders");
        orders.MapGet("/{id:int}/credit-notes", ListAsync)
            .WithName("GetOrderCreditNotes")
            .ProducesProblem(StatusCodes.Status404NotFound);
        orders.MapPost("/{id:int}/credit-notes", IssueAsync)
            .WithName("IssueCreditNote")
            .WithValidation<CreditNoteRequest>()
            .WithIdempotency<CreditNoteRequest>()
            .WritesETag()
            .RequiresIfMatch()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        return api;
    }

    private static async Task<Results<Ok<CreditNotesResponse>, ProblemHttpResult>> ListAsync(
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
        return TypedResults.Ok(await CreditNoteViews.BuildAsync(
            db, invoice, order, branch, await authorization.IsAllowedAsync(http.User, branch.Ref, Policies.ManageBranch), ct));
    }

    /// <summary>Issues a credit note. Only a region manager of the branch's region or an admin may.</summary>
    private static Task<Results<Ok<SettlementResponse>, ProblemHttpResult, ValidationProblem>> IssueAsync(
        int id, CreditNoteRequest request, SettlementContext context, CreditNoteIssuer issuer, IInvoiceNotices notices, IAuthorizationService authorization, IHttpContextAccessor accessor) =>
        context.RunAsync(id, async (order, branch, now) =>
        {
            var user = accessor.HttpContext!.User;
            if (!await authorization.IsAllowedAsync(user, branch.Ref, Policies.ManageBranch))
            {
                return ApiProblem.Forbidden("Only a region manager or an admin can issue a credit note.");
            }

            if (await context.Db.Invoices().AsNoTracking().SingleOrDefaultAsync(i => i.OrderId == order.Id, context.Ct) is not { } invoice)
            {
                return ApiProblem.Conflict(
                    ErrorCodes.InvalidTransition, "The order's status does not allow this.", "Only an order with an invoice can have a credit note.");
            }

            var (note, problems) = await issuer.IssueAsync(
                invoice, branch.RegionId, [.. request.Lines.Select(l => new CreditRequest(l.Kind, l.Index, l.Amount))], request.Reason.Trim(), context.UserId, now, context.Ct);
            if (note is null)
            {
                return ApiProblem.Validation(problems
                    .GroupBy(p => $"lines[{p.Position}].amount")
                    .ToDictionary(g => g.Key, g => g.Select(p => p.Message).ToArray()));
            }

            // Read before the note is added: what the branch owes now, and after it.
            var figures = await SettlementViews.FiguresAsync(context.Db, order, context.Ct);
            var owedBack = SettlementCalculator.MaxRefund(
                figures.Balance + figures.WrittenOff - note.Total
                - SettlementCalculator.WrittenOff(invoice.WrittenOff, figures.Credited + note.Total));
            context.Db.CreditNotes().Add(note);
            await notices.CreditNoteIssuedAsync(
                order.CustomerId, order.Number, note.Number, Money.Of(note.Total, order.Currency), note.Reason,
                Money.Of(owedBack, order.Currency), context.Ct);
            order.Events.Add(context.Event(
                OrderEventType.CreditNoteIssued, order, now, new(Amount: Money.Of(note.Total, order.Currency), Reason: note.Reason, Detail: note.Number)));
            return null;
        });
}
