using FluentValidation;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Infrastructure.Validation;

namespace RentalMimic.Api.Modules.Auth;

public sealed record LoginRequest(string Email, string Password);

public sealed record MeResponse(
    int Id, string Email, string DisplayName, UserRole Role, int? HomeBranchId, int? RegionId);

public sealed class LoginRequestValidator : AbstractValidator<LoginRequest>
{
    public LoginRequestValidator()
    {
        RuleFor(r => r.Email).NotEmpty().WithMessage("Enter your email address.")
            .EmailAddress().WithMessage("Enter a valid email address.");
        RuleFor(r => r.Password).NotEmpty().WithMessage("Enter your password.");
    }
}

public static class AuthEndpoints
{
    public const string InvalidCredentials = "INVALID_CREDENTIALS";

    public static RouteGroupBuilder MapAuth(this RouteGroupBuilder api)
    {
        var auth = api.MapGroup("/auth").WithTags("Auth");

        auth.MapPost("/login", LoginAsync)
            .WithName("Login")
            .AllowAnonymous()
            .WithValidation<LoginRequest>()
            .RequireRateLimiting(SignInRateLimit.Policy)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        auth.MapPost("/logout", LogoutAsync)
            .WithName("Logout")
            .AllowAnonymous();

        auth.MapGet("/me", MeAsync)
            .WithName("GetMe");

        return api;
    }

    /// <summary>
    /// Signs in with a session cookie. A wrong email, a wrong password and a locked account all get
    /// the same 401, so the answer does not reveal which accounts exist.
    /// </summary>
    private static async Task<Results<Ok<MeResponse>, ProblemHttpResult>> LoginAsync(
        LoginRequest request, UserManager<AppUser> users, SignInManager<AppUser> signIn)
    {
        var user = await users.FindByEmailAsync(request.Email);
        if (user is not null)
        {
            var result = await signIn.PasswordSignInAsync(user, request.Password, isPersistent: false, lockoutOnFailure: true);
            if (result.Succeeded)
            {
                return TypedResults.Ok(await ToMeAsync(user, users));
            }
        }

        return ApiProblem.Create(
            StatusCodes.Status401Unauthorized, InvalidCredentials, "The email or password is not right.");
    }

    private static async Task<NoContent> LogoutAsync(SignInManager<AppUser> signIn)
    {
        await signIn.SignOutAsync();
        return TypedResults.NoContent();
    }

    private static async Task<Results<Ok<MeResponse>, ProblemHttpResult>> MeAsync(
        HttpContext http, UserManager<AppUser> users)
    {
        var user = await users.GetUserAsync(http.User);
        return user is null
            ? ApiProblem.Create(StatusCodes.Status401Unauthorized, ErrorCodes.Unauthenticated, "You are not signed in.")
            : TypedResults.Ok(await ToMeAsync(user, users));
    }

    private static async Task<MeResponse> ToMeAsync(AppUser user, UserManager<AppUser> users)
    {
        var roles = await users.GetRolesAsync(user);
        var role = Enum.Parse<UserRole>(roles.Single());
        return new MeResponse(user.Id, user.Email ?? string.Empty, user.DisplayName, role, user.HomeBranchId, user.RegionId);
    }
}
