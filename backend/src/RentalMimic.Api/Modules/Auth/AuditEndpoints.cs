using System.ComponentModel;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Infrastructure.Security;

namespace RentalMimic.Api.Modules.Auth;

/// <summary>One audit entry, with the names of the users it names as they are now.</summary>
public sealed record AuditEntryResponse(
    long Id,
    DateTimeOffset At,
    AuditKind Kind,
    int? ActorUserId,
    string? ActorName,
    int? SubjectUserId,
    string? SubjectName,
    string? Email,
    string Details,
    string? IpAddress);

/// <summary>The audit log (M10), for admins: newest first, filtered and paged.</summary>
public static class AuditEndpoints
{
    public static RouteGroupBuilder MapAudit(this RouteGroupBuilder api)
    {
        api.MapGet("/audit", ListAsync)
            .WithTags("Audit")
            .WithName("ListAuditEntries")
            .RequireAuthorization(Policies.Admin)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        return api;
    }

    private static async Task<Ok<PagedResult<AuditEntryResponse>>> ListAsync(
        [Description("Only entries by or about this user.")] int? userId,
        [Description("Only entries of this kind.")] AuditKind? kind,
        [Description("Only entries at or after this time.")] DateTimeOffset? from,
        [Description("Only entries before this time.")] DateTimeOffset? to,
        [Description("Page number, from 1. Values out of range are clamped.")] int? page,
        [Description("Items per page, 1 to 100, default 20. Values out of range are clamped.")] int? pageSize,
        AppDbContext db,
        CancellationToken ct)
    {
        var entries = db.AuditEntries().AsNoTracking();
        if (userId is { } user)
        {
            entries = entries.Where(e => e.ActorUserId == user || e.SubjectUserId == user);
        }

        if (kind is { } wanted)
        {
            entries = entries.Where(e => e.Kind == wanted);
        }

        if (from is { } start)
        {
            entries = entries.Where(e => e.At >= start);
        }

        if (to is { } end)
        {
            entries = entries.Where(e => e.At < end);
        }

        var result = await entries
            .OrderByDescending(e => e.At)
            .ThenByDescending(e => e.Id)
            .Select(e => new AuditEntryResponse(
                e.Id,
                e.At,
                e.Kind,
                e.ActorUserId,
                db.Users.Where(u => u.Id == e.ActorUserId).Select(u => u.DisplayName).FirstOrDefault(),
                e.SubjectUserId,
                db.Users.Where(u => u.Id == e.SubjectUserId).Select(u => u.DisplayName).FirstOrDefault(),
                e.Email,
                e.Details,
                e.IpAddress))
            .ToPagedResultAsync(page, pageSize, ct);
        return TypedResults.Ok(result);
    }
}
