using System.ComponentModel;
using FluentValidation;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Infrastructure.OpenApi;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Infrastructure.Validation;
using RentalMimic.Api.Modules.Branches;

namespace RentalMimic.Api.Modules.Auth;

public sealed record UserSummary(
    int Id,
    string Email,
    string DisplayName,
    UserRole Role,
    int? HomeBranchId,
    string? HomeBranchCode,
    int? RegionId,
    string? RegionName,
    bool IsActive,
    bool TwoFactorEnabled);

public sealed record UserResponse(
    int Id,
    string Email,
    string DisplayName,
    UserRole Role,
    int? HomeBranchId,
    string? HomeBranchCode,
    int? RegionId,
    string? RegionName,
    bool IsActive,
    bool TwoFactorEnabled,
    bool IsLockedOut,
    string Version);

/// <summary>Who a user is and where they work: what an admin sets when creating or changing one.</summary>
public interface IUserAccess
{
    string DisplayName { get; }

    UserRole Role { get; }

    int? HomeBranchId { get; }

    int? RegionId { get; }
}

/// <summary>A new user with a first password. Staff need a home branch, region managers a region.</summary>
public sealed record CreateUserRequest(
    string Email, string DisplayName, UserRole Role, string Password, int? HomeBranchId = null, int? RegionId = null) : IUserAccess;

/// <summary>A user's name, role, home branch and region. The email stays as it is.</summary>
public sealed record UpdateUserRequest(string DisplayName, UserRole Role, int? HomeBranchId = null, int? RegionId = null) : IUserAccess;

/// <summary>A new password an admin sets for a user.</summary>
public sealed record SetPasswordRequest(string Password);

internal sealed class UserAccessValidator : AbstractValidator<IUserAccess>
{
    public UserAccessValidator()
    {
        RuleFor(u => u.DisplayName).NotEmpty().WithMessage("Enter a name.")
            .MaximumLength(100).WithMessage("Use at most 100 characters.");
        RuleFor(u => u.Role).IsInEnum().WithMessage("Choose admin, region manager or staff.");
        RuleFor(u => u.HomeBranchId).NotNull().WithMessage("Choose a home branch.")
            .When(u => u.Role == UserRole.Staff);
        RuleFor(u => u.HomeBranchId).Null().WithMessage("Only staff have a home branch.")
            .When(u => u.Role != UserRole.Staff);
        RuleFor(u => u.RegionId).NotNull().WithMessage("Choose a region.")
            .When(u => u.Role == UserRole.RegionManager);
        RuleFor(u => u.RegionId).Null().WithMessage("Only region managers have a region.")
            .When(u => u.Role != UserRole.RegionManager);
    }
}

public sealed class CreateUserRequestValidator : AbstractValidator<CreateUserRequest>
{
    public CreateUserRequestValidator()
    {
        Include(new UserAccessValidator());
        RuleFor(u => u.Email).NotEmpty().WithMessage("Enter an email address.")
            .MaximumLength(256).WithMessage("Use at most 256 characters.")
            .EmailAddress().WithMessage("Enter an email address such as name@example.com.");
        RuleFor(u => u.Password).NotEmpty().WithMessage("Enter a password.");
    }
}

public sealed class UpdateUserRequestValidator : AbstractValidator<UpdateUserRequest>
{
    public UpdateUserRequestValidator() => Include(new UserAccessValidator());
}

public sealed class SetPasswordRequestValidator : AbstractValidator<SetPasswordRequest>
{
    public SetPasswordRequestValidator() =>
        RuleFor(r => r.Password).NotEmpty().WithMessage("Enter a password.");
}

/// <summary>
/// User management (M10), for admins only. An admin cannot disable themselves or change their own
/// role, so an active admin always remains. Disabling a user and setting their password renew
/// the user's security stamp, which ends their sessions at their next request.
/// </summary>
public static class UserEndpoints
{
    public const string CannotChangeOwnAccess = "CANNOT_CHANGE_OWN_ACCESS";

    public static RouteGroupBuilder MapUsers(this RouteGroupBuilder api)
    {
        var users = api.MapGroup("/users").WithTags("Users").RequireAuthorization(Policies.Admin);

        users.MapGet("", ListAsync).WithName("ListUsers").ProducesProblem(StatusCodes.Status403Forbidden);
        users.MapGet("/{id:int}", GetAsync)
            .WithName("GetUser")
            .WritesETag()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        users.MapPost("", CreateAsync)
            .WithName("CreateUser")
            .WithValidation<CreateUserRequest>()
            .WritesETag()
            .ProducesProblem(StatusCodes.Status403Forbidden);
        users.MapPut("/{id:int}", UpdateAsync)
            .WithName("UpdateUser")
            .WithValidation<UpdateUserRequest>()
            .WritesETag()
            .RequiresIfMatch()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        users.MapPost("/{id:int}/disable", DisableAsync)
            .WithName("DisableUser")
            .WritesETag()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        users.MapPost("/{id:int}/enable", EnableAsync)
            .WithName("EnableUser")
            .WritesETag()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        users.MapPost("/{id:int}/password", SetPasswordAsync)
            .WithName("SetUserPassword")
            .WithValidation<SetPasswordRequest>()
            .WritesETag()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        users.MapDelete("/{id:int}/two-factor", ResetTwoFactorAsync)
            .WithName("ResetUserTwoFactor")
            .WritesETag()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return api;
    }

    /// <summary>
    /// A user with their one role, branch and region, as a query can read them. Its members are
    /// set by name, so EF can filter and sort on them after the projection.
    /// </summary>
    private sealed class UserRow
    {
        public int Id { get; init; }

        public string? Email { get; init; }

        public string DisplayName { get; init; } = string.Empty;

        public string? Role { get; init; }

        public int? HomeBranchId { get; init; }

        public string? HomeBranchCode { get; init; }

        public int? RegionId { get; init; }

        public string? RegionName { get; init; }

        public bool IsActive { get; init; }

        public bool TwoFactorEnabled { get; init; }

        public DateTimeOffset? LockoutEnd { get; init; }

        public string? Version { get; init; }
    }

    /// <summary>Staff only: customer logins (M12) are not users here, and are not found.</summary>
    private static IQueryable<UserRow> Rows(AppDbContext db) =>
        from u in db.Users.AsNoTracking()
        where u.Kind == UserKind.Staff
        select new UserRow
        {
            Id = u.Id,
            Email = u.Email,
            DisplayName = u.DisplayName,
            Role = (from ur in db.UserRoles join r in db.Roles on ur.RoleId equals r.Id where ur.UserId == u.Id select r.Name).FirstOrDefault(),
            HomeBranchId = u.HomeBranchId,
            HomeBranchCode = db.Branches().Where(b => b.Id == u.HomeBranchId).Select(b => b.Code).FirstOrDefault(),
            RegionId = u.RegionId,
            RegionName = db.Regions().Where(r => r.Id == u.RegionId).Select(r => r.Name).FirstOrDefault(),
            IsActive = u.IsActive,
            TwoFactorEnabled = u.TwoFactorEnabled,
            LockoutEnd = u.LockoutEnd,
            Version = u.ConcurrencyStamp,
        };

    /// <summary>Users by name. <c>q</c> matches part of the name or email.</summary>
    private static async Task<Ok<PagedResult<UserSummary>>> ListAsync(
        [Description("Part of a user's name or email; case does not matter.")] string? q,
        [Description("Only users with this role.")] UserRole? role,
        [Description("Only active (true) or disabled (false) users.")] bool? active,
        [Description("Page number, from 1. Values out of range are clamped.")] int? page,
        [Description("Items per page, 1 to 100, default 20. Values out of range are clamped.")] int? pageSize,
        AppDbContext db,
        CancellationToken ct)
    {
        var query = Rows(db);
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim();
            query = query.Where(u => u.DisplayName.Contains(term) || u.Email!.Contains(term));
        }

        if (role is { } wanted)
        {
            var name = wanted.ToString();
            query = query.Where(u => u.Role == name);
        }

        if (active is { } isActive)
        {
            query = query.Where(u => u.IsActive == isActive);
        }

        var result = await query.OrderBy(u => u.DisplayName).ThenBy(u => u.Id).ToPagedResultAsync(page, pageSize, ct);
        return TypedResults.Ok(new PagedResult<UserSummary>(
            [.. result.Items.Select(ToSummary)], result.Page, result.PageSize, result.Total));
    }

    private static async Task<Results<Ok<UserResponse>, ProblemHttpResult>> GetAsync(
        int id, AppDbContext db, HttpResponse response, CancellationToken ct)
    {
        var row = await Rows(db).SingleOrDefaultAsync(u => u.Id == id, ct);
        if (row is null)
        {
            return ApiProblem.NotFound("The user");
        }

        ETags.Write(response, row.Version ?? string.Empty);
        return TypedResults.Ok(ToResponse(row));
    }

    private static async Task<Results<Created<UserResponse>, ValidationProblem>> CreateAsync(
        CreateUserRequest request, AppDbContext db, UserManager<AppUser> users, AuditLog audit, HttpResponse response, CancellationToken ct)
    {
        if (await CheckPlaceAsync(request, db, ct) is { } placeProblem)
        {
            return placeProblem;
        }

        var email = request.Email.Trim();
        var user = new AppUser
        {
            UserName = email,
            Email = email,
            DisplayName = request.DisplayName.Trim(),
            HomeBranchId = request.HomeBranchId,
            RegionId = request.RegionId,
        };

        var place = await DescribePlaceAsync(db, request.HomeBranchId, request.RegionId, ct);
        var created = await audit.ChangeAsync(
            async () =>
            {
                var result = await users.CreateAsync(user, request.Password);
                if (result.Succeeded)
                {
                    Check(await users.AddToRoleAsync(user, request.Role.ToString()));
                }

                return result;
            },
            () => new AuditDraft(
                AuditKind.UserCreated,
                user.Id,
                DescribeCreated(user.DisplayName, email, request.Role, place)),
            ct);
        if (!created.Succeeded)
        {
            return ToValidation(created);
        }

        var row = await Rows(db).SingleAsync(u => u.Id == user.Id, ct);
        ETags.Write(response, row.Version ?? string.Empty);
        return TypedResults.Created($"/api/users/{user.Id}", ToResponse(row));
    }

    /// <summary>
    /// Needs <c>If-Match</c> with the version that was loaded. The new role, branch and region
    /// reach the user's open sessions at their next request.
    /// </summary>
    private static async Task<Results<Ok<UserResponse>, ProblemHttpResult, ValidationProblem>> UpdateAsync(
        int id,
        UpdateUserRequest request,
        AppDbContext db,
        UserManager<AppUser> users,
        AuditLog audit,
        HttpContext http,
        CancellationToken ct)
    {
        var user = await FindAsync(users, id);
        if (user is null)
        {
            return ApiProblem.NotFound("The user");
        }

        if (ETags.CheckIfMatch(http.Request, user.ConcurrencyStamp) is { } versionProblem)
        {
            return versionProblem;
        }

        var role = (await users.GetRolesAsync(user)).Single();
        if (IsSelf(http, user) && role != request.Role.ToString())
        {
            return ApiProblem.Validation("role", "You cannot change your own role.");
        }

        if (await CheckPlaceAsync(request, db, ct) is { } placeProblem)
        {
            return placeProblem;
        }

        var changes = await DescribeChangesAsync(db, user, Enum.Parse<UserRole>(role), request, ct);
        var updated = await audit.ChangeAsync(
            async () =>
            {
                user.DisplayName = request.DisplayName.Trim();
                user.HomeBranchId = request.HomeBranchId;
                user.RegionId = request.RegionId;
                var result = await users.UpdateAsync(user);
                if (result.Succeeded && role != request.Role.ToString())
                {
                    Check(await users.RemoveFromRoleAsync(user, role));
                    Check(await users.AddToRoleAsync(user, request.Role.ToString()));
                }

                return result;
            },
            () => changes.Count == 0 ? null : new AuditDraft(AuditKind.UserChanged, user.Id, string.Join(" ", changes)),
            ct);
        if (!updated.Succeeded)
        {
            return updated.Errors.Any(e => e.Code == nameof(IdentityErrorDescriber.ConcurrencyFailure))
                ? ApiProblem.StaleVersion()
                : ToValidation(updated);
        }

        return await RespondAsync(db, user.Id, http.Response, ct);
    }

    /// <summary>Disabling ends the user's sessions at their next request. A disabled user stays disabled.</summary>
    private static async Task<Results<Ok<UserResponse>, ProblemHttpResult>> DisableAsync(
        int id, AppDbContext db, UserManager<AppUser> users, AuditLog audit, HttpContext http, CancellationToken ct)
    {
        var user = await FindAsync(users, id);
        if (user is null)
        {
            return ApiProblem.NotFound("The user");
        }

        if (IsSelf(http, user))
        {
            return ApiProblem.Conflict(CannotChangeOwnAccess, "You cannot disable your own account.");
        }

        if (user.IsActive)
        {
            Check(await audit.ChangeAsync(
                () =>
                {
                    user.IsActive = false;
                    return users.UpdateSecurityStampAsync(user);
                },
                () => new AuditDraft(AuditKind.UserDisabled, user.Id, DescribeDisabled(user.DisplayName)),
                ct));
        }

        return await RespondAsync(db, user.Id, http.Response, ct);
    }

    private static async Task<Results<Ok<UserResponse>, ProblemHttpResult>> EnableAsync(
        int id, AppDbContext db, UserManager<AppUser> users, AuditLog audit, HttpResponse response, CancellationToken ct)
    {
        var user = await FindAsync(users, id);
        if (user is null)
        {
            return ApiProblem.NotFound("The user");
        }

        if (!user.IsActive)
        {
            Check(await audit.ChangeAsync(
                () =>
                {
                    user.IsActive = true;
                    return users.UpdateAsync(user);
                },
                () => new AuditDraft(AuditKind.UserEnabled, user.Id, $"Enabled {user.DisplayName}."),
                ct));
        }

        return await RespondAsync(db, user.Id, response, ct);
    }

    /// <summary>
    /// Sets a new password, which ends the user's sessions at their next request, and lifts a
    /// lockout. The password must pass the same rules as any other.
    /// </summary>
    private static async Task<Results<Ok<UserResponse>, ProblemHttpResult, ValidationProblem>> SetPasswordAsync(
        int id, SetPasswordRequest request, AppDbContext db, UserManager<AppUser> users, AuditLog audit, HttpResponse response, CancellationToken ct)
    {
        var user = await FindAsync(users, id);
        if (user is null)
        {
            return ApiProblem.NotFound("The user");
        }

        var errors = new List<IdentityError>();
        foreach (var validator in users.PasswordValidators)
        {
            var result = await validator.ValidateAsync(users, user, request.Password);
            errors.AddRange(result.Errors);
        }

        if (errors.Count > 0)
        {
            return ToValidation(IdentityResult.Failed([.. errors]));
        }

        Check(await audit.ChangeAsync(
            () =>
            {
                user.PasswordHash = users.PasswordHasher.HashPassword(user, request.Password);
                user.LockoutEnd = null;
                user.AccessFailedCount = 0;
                return users.UpdateSecurityStampAsync(user);
            },
            () => new AuditDraft(AuditKind.PasswordSet, user.Id, $"Set a new password for {user.DisplayName}."),
            ct));
        return await RespondAsync(db, user.Id, response, ct);
    }

    /// <summary>
    /// Turns off two-factor sign-in for a user who has lost their device. They then sign in with
    /// the password alone, and their open sessions end at their next request.
    /// </summary>
    private static async Task<Results<Ok<UserResponse>, ProblemHttpResult>> ResetTwoFactorAsync(
        int id, AppDbContext db, UserManager<AppUser> users, AuditLog audit, HttpResponse response, CancellationToken ct)
    {
        var user = await FindAsync(users, id);
        if (user is null)
        {
            return ApiProblem.NotFound("The user");
        }

        if (user.TwoFactorEnabled)
        {
            Check(await audit.ChangeAsync(
                async () =>
                {
                    await TwoFactorEndpoints.TurnOffAsync(users, user);
                    return IdentityResult.Success;
                },
                () => new AuditDraft(AuditKind.TwoFactorReset, user.Id, $"Turned off two-factor sign-in for {user.DisplayName}."),
                ct));
        }

        return await RespondAsync(db, user.Id, response, ct);
    }

    /// <summary>Each field an update changes, from what to what, as sentences for the audit log.</summary>
    private static async Task<List<string>> DescribeChangesAsync(
        AppDbContext db, AppUser user, UserRole role, UpdateUserRequest request, CancellationToken ct)
    {
        var changes = new List<string>();
        var name = request.DisplayName.Trim();
        if (name != user.DisplayName)
        {
            changes.Add($"Name: {user.DisplayName} to {name}.");
        }

        if (role != request.Role)
        {
            changes.Add($"Role: {DescribeRole(role)} to {DescribeRole(request.Role)}.");
        }

        if (user.HomeBranchId != request.HomeBranchId)
        {
            changes.Add($"Home branch: {await BranchCodeAsync(db, user.HomeBranchId, ct) ?? "none"} to {await BranchCodeAsync(db, request.HomeBranchId, ct) ?? "none"}.");
        }

        if (user.RegionId != request.RegionId)
        {
            changes.Add($"Region: {await RegionNameAsync(db, user.RegionId, ct) ?? "none"} to {await RegionNameAsync(db, request.RegionId, ct) ?? "none"}.");
        }

        return changes;
    }

    private static async Task<string?> DescribePlaceAsync(AppDbContext db, int? branchId, int? regionId, CancellationToken ct) =>
        await BranchCodeAsync(db, branchId, ct) ?? await RegionNameAsync(db, regionId, ct);

    private static async Task<string?> BranchCodeAsync(AppDbContext db, int? id, CancellationToken ct) =>
        id is null ? null : await db.Branches().Where(b => b.Id == id).Select(b => b.Code).SingleOrDefaultAsync(ct);

    private static async Task<string?> RegionNameAsync(AppDbContext db, int? id, CancellationToken ct) =>
        id is null ? null : await db.Regions().Where(r => r.Id == id).Select(r => r.Name).SingleOrDefaultAsync(ct);

    /// <summary>The audit log's words for a new user, an admin's or a seeded one.</summary>
    internal static string DescribeCreated(string displayName, string email, UserRole role, string? place) =>
        $"Created {displayName} ({email}) as {DescribeRole(role)}{(place is null ? string.Empty : $" at {place}")}.";

    internal static string DescribeDisabled(string displayName) => $"Disabled {displayName}.";

    private static string DescribeRole(UserRole role) => role switch
    {
        UserRole.Admin => "admin",
        UserRole.RegionManager => "region manager",
        _ => "staff",
    };

    /// <summary>Staff work at an active branch that exists; region managers manage a region that exists.</summary>
    private static async Task<ValidationProblem?> CheckPlaceAsync(IUserAccess request, AppDbContext db, CancellationToken ct)
    {
        if (request.HomeBranchId is { } branchId)
        {
            var branch = await db.Branches().AsNoTracking().Where(b => b.Id == branchId).Select(b => new { b.IsActive }).SingleOrDefaultAsync(ct);
            if (branch is null)
            {
                return ApiProblem.Validation("homeBranchId", "Choose a home branch.");
            }

            if (!branch.IsActive)
            {
                return ApiProblem.Validation("homeBranchId", "This branch is inactive.");
            }
        }

        if (request.RegionId is { } regionId && !await db.Regions().AnyAsync(r => r.Id == regionId, ct))
        {
            return ApiProblem.Validation("regionId", "Choose a region.");
        }

        return null;
    }

    /// <summary>A staff user by id; a customer login (M12) is not found.</summary>
    private static async Task<AppUser?> FindAsync(UserManager<AppUser> users, int id) =>
        await users.FindByIdAsync(id.ToString(System.Globalization.CultureInfo.InvariantCulture)) is { Kind: UserKind.Staff } user
            ? user
            : null;

    private static bool IsSelf(HttpContext http, AppUser user) =>
        UserScope.From(http.User)?.UserId == user.Id;

    private static async Task<Ok<UserResponse>> RespondAsync(AppDbContext db, int id, HttpResponse response, CancellationToken ct)
    {
        var row = await Rows(db).SingleAsync(u => u.Id == id, ct);
        ETags.Write(response, row.Version ?? string.Empty);
        return TypedResults.Ok(ToResponse(row));
    }

    /// <summary>Identity's errors as field errors: a taken email on <c>email</c>, password rules on the password field.</summary>
    private static ValidationProblem ToValidation(IdentityResult result)
    {
        var errors = new Dictionary<string, List<string>>();
        foreach (var error in result.Errors)
        {
            var (field, message) = error.Code switch
            {
                nameof(IdentityErrorDescriber.DuplicateEmail) or nameof(IdentityErrorDescriber.DuplicateUserName) =>
                    ("email", "Another user has this email address."),
                nameof(IdentityErrorDescriber.InvalidEmail) or nameof(IdentityErrorDescriber.InvalidUserName) =>
                    ("email", "Enter an email address such as name@example.com."),
                _ when error.Code.StartsWith("Password", StringComparison.Ordinal) => ("password", error.Description),
                _ => (string.Empty, error.Description),
            };
            if (!errors.TryGetValue(field, out var messages))
            {
                errors[field] = messages = [];
            }

            if (!messages.Contains(message))
            {
                messages.Add(message);
            }
        }

        return ApiProblem.Validation(errors.ToDictionary(e => e.Key, e => e.Value.ToArray()));
    }

    /// <summary>Changes the validation and the checks above rule out; anything else is a bug.</summary>
    private static void Check(IdentityResult result)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException(string.Join(" ", result.Errors.Select(e => e.Description)));
        }
    }

    private static UserSummary ToSummary(UserRow u) => new(
        u.Id, u.Email ?? string.Empty, u.DisplayName, ParseRole(u.Role), u.HomeBranchId, u.HomeBranchCode, u.RegionId, u.RegionName,
        u.IsActive, u.TwoFactorEnabled);

    /// <summary>Identity's lockout follows the real time, not the app's clock, so the answer does too.</summary>
    private static UserResponse ToResponse(UserRow u) => new(
        u.Id, u.Email ?? string.Empty, u.DisplayName, ParseRole(u.Role), u.HomeBranchId, u.HomeBranchCode, u.RegionId, u.RegionName,
        u.IsActive, u.TwoFactorEnabled, u.LockoutEnd > DateTimeOffset.UtcNow, u.Version ?? string.Empty);

    private static UserRole ParseRole(string? role) => Enum.Parse<UserRole>(role ?? nameof(UserRole.Staff));
}
