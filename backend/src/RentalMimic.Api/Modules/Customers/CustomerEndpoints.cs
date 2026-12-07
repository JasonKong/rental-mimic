using System.ComponentModel;
using System.Linq.Expressions;
using System.Security.Claims;
using FluentValidation;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Infrastructure.OpenApi;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Infrastructure.Validation;

namespace RentalMimic.Api.Modules.Customers;

public sealed record CustomerSummary(
    int Id, string Code, string Name, CustomerType Type, decimal DiscountPercent, string? Email, string? Phone, bool IsActive);

public sealed record CustomerResponse(
    int Id,
    string Code,
    string Name,
    CustomerType Type,
    decimal DiscountPercent,
    string? Email,
    string? Phone,
    bool IsActive,
    string Version,
    [property: Description("The customer's login on the storefront (M12), or null when it has none.")] CustomerOnlineLogin? OnlineLogin);

/// <summary>
/// A customer's login on the storefront. A login is linked to its customer when its email is
/// confirmed, so only a confirmed login is ever shown here.
/// </summary>
public sealed record CustomerOnlineLogin(string Email, CustomerLoginStatus Status);

/// <summary>Active, locked by staff, or closed by the customer on the storefront.</summary>
public enum CustomerLoginStatus
{
    Active,
    Locked,
    Closed,
}

/// <summary>The fields a customer's create and update requests share.</summary>
public interface ICustomerDetails
{
    string Name { get; }

    CustomerType Type { get; }

    decimal DiscountPercent { get; }

    string? Email { get; }

    string? Phone { get; }
}

/// <summary>A new customer. Only admins may give a discount.</summary>
public sealed record CreateCustomerRequest(
    string Name,
    CustomerType Type,
    string? Email = null,
    string? Phone = null,
    decimal DiscountPercent = 0) : ICustomerDetails;

/// <summary>Every field of a customer. Only admins may change the discount.</summary>
public sealed record UpdateCustomerRequest(
    string Name,
    CustomerType Type,
    decimal DiscountPercent,
    bool IsActive,
    string? Email = null,
    string? Phone = null) : ICustomerDetails;

/// <summary>The customer rules of the design's M4 section.</summary>
public static class CustomerRules
{
    public const decimal MaxDiscountPercent = 50;

    /// <summary>0 to 50 percent, in hundredths of a percent.</summary>
    public static bool IsDiscount(decimal percent) =>
        percent is >= 0 and <= MaxDiscountPercent && decimal.Round(percent, 2) == percent;
}

internal sealed class CustomerDetailsValidator : AbstractValidator<ICustomerDetails>
{
    public CustomerDetailsValidator()
    {
        RuleFor(c => c.Name).NotEmpty().WithMessage("Enter a name.")
            .MaximumLength(100).WithMessage("Use at most 100 characters.");
        RuleFor(c => c.Type).IsInEnum().WithMessage("Choose walk-in or account.");
        RuleFor(c => c.Email).Must(email => !string.IsNullOrWhiteSpace(email))
            .When(c => c.Type == CustomerType.Account).WithMessage("Account customers need an email.");
        RuleFor(c => c.Email!.Trim()).MaximumLength(254).WithMessage("Use at most 254 characters.")
            .EmailAddress().WithMessage("Enter an email address such as name@example.com.")
            .OverridePropertyName(nameof(ICustomerDetails.Email))
            .When(c => !string.IsNullOrWhiteSpace(c.Email));
        RuleFor(c => c.Phone).Must(phone => !string.IsNullOrWhiteSpace(phone))
            .When(c => c.Type == CustomerType.WalkIn).WithMessage("Walk-in customers need a phone number.");
        RuleFor(c => c.Phone!.Trim()).MaximumLength(30).WithMessage("Use at most 30 characters.")
            .Matches(@"^[0-9 +()\-]*\z").WithMessage("Use digits, spaces and + ( ) - only.")
            .OverridePropertyName(nameof(ICustomerDetails.Phone))
            .When(c => !string.IsNullOrWhiteSpace(c.Phone));
        RuleFor(c => c.DiscountPercent).Must(CustomerRules.IsDiscount)
            .WithMessage($"Use 0 to {CustomerRules.MaxDiscountPercent} percent, to two decimal places.");
        RuleFor(c => c.DiscountPercent).Equal(0)
            .When(c => c.Type == CustomerType.WalkIn && CustomerRules.IsDiscount(c.DiscountPercent))
            .WithMessage("Walk-in customers have no discount.");
    }
}

public sealed class CreateCustomerRequestValidator : AbstractValidator<CreateCustomerRequest>
{
    public CreateCustomerRequestValidator() => Include(new CustomerDetailsValidator());
}

public sealed class UpdateCustomerRequestValidator : AbstractValidator<UpdateCustomerRequest>
{
    public UpdateCustomerRequestValidator() => Include(new CustomerDetailsValidator());
}

/// <summary>
/// Customers belong to the whole company, not to a branch: every signed-in user can find, add
/// and change them. Only admins give or change a discount.
/// </summary>
public static class CustomerEndpoints
{
    private static readonly string[] SortOptions = ["name", "-name", "code", "-code"];

    public static RouteGroupBuilder MapCustomers(this RouteGroupBuilder api)
    {
        var customers = api.MapGroup("/customers").WithTags("Customers");

        customers.MapGet("", ListAsync).WithName("ListCustomers").ProducesValidationProblem();
        customers.MapGet("/{id:int}", GetAsync).WithName("GetCustomer").WritesETag().ProducesProblem(StatusCodes.Status404NotFound);
        customers.MapPost("", CreateAsync)
            .WithName("CreateCustomer")
            .WithValidation<CreateCustomerRequest>()
            .WritesETag()
            .ProducesProblem(StatusCodes.Status403Forbidden);
        customers.MapPut("/{id:int}", UpdateAsync)
            .WithName("UpdateCustomer")
            .WithValidation<UpdateCustomerRequest>()
            .WritesETag()
            .RequiresIfMatch()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        customers.MapCustomerLogins();

        return api;
    }

    private static readonly Expression<Func<Customer, CustomerSummary>> ToSummary =
        c => new CustomerSummary(c.Id, c.Code, c.Name, c.Type, c.DiscountPercent, c.Email, c.Phone, c.IsActive);

    /// <summary>
    /// Customers by name, or by code. <c>q</c> matches part of the code, name, email or phone.
    /// The code follows the ID, so sorting by code sorts by ID, which stays right past CUS-99999.
    /// </summary>
    private static async Task<Results<Ok<PagedResult<CustomerSummary>>, ValidationProblem>> ListAsync(
        [Description("Part of a customer code, name, email or phone number; case does not matter.")] string? q,
        [Description("Only walk-in or only account customers.")] CustomerType? type,
        [Description("Only active (true) or inactive (false) customers.")] bool? active,
        [Description("name (the default), -name, code or -code; a leading minus sorts in descending order.")] string? sort,
        [Description("Page number, from 1. Values out of range are clamped.")] int? page,
        [Description("Items per page, 1 to 100, default 20. Values out of range are clamped.")] int? pageSize,
        AppDbContext db,
        CancellationToken ct)
    {
        var order = string.IsNullOrEmpty(sort) ? "name" : sort;
        if (!SortOptions.Contains(order, StringComparer.Ordinal))
        {
            return ApiProblem.Validation("sort", "Sort by name, -name, code or -code.");
        }

        var query = db.Customers().AsNoTracking();
        if (type is { } customerType)
        {
            query = query.Where(c => c.Type == customerType);
        }

        if (active is { } isActive)
        {
            query = query.Where(c => c.IsActive == isActive);
        }

        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim();
            query = query.Where(c =>
                c.Code.Contains(term) || c.Name.Contains(term) || c.Email!.Contains(term) || c.Phone!.Contains(term));
        }

        query = order switch
        {
            "-name" => query.OrderByDescending(c => c.Name).ThenBy(c => c.Id),
            "code" => query.OrderBy(c => c.Id),
            "-code" => query.OrderByDescending(c => c.Id),
            _ => query.OrderBy(c => c.Name).ThenBy(c => c.Id),
        };

        return TypedResults.Ok(await query
            .Select(ToSummary)
            .ToPagedResultAsync(page, pageSize, ct));
    }

    private static async Task<Results<Ok<CustomerResponse>, ProblemHttpResult>> GetAsync(
        int id, AppDbContext db, HttpResponse response, CancellationToken ct)
    {
        var customer = await db.Customers().AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, ct);
        if (customer is null)
        {
            return ApiProblem.NotFound("The customer");
        }

        ETags.Write(response, customer.RowVersion);
        return TypedResults.Ok(await ToResponseAsync(customer, db, ct));
    }

    private static async Task<Results<Created<CustomerResponse>, ProblemHttpResult>> CreateAsync(
        CreateCustomerRequest request, AppDbContext db, HttpContext http, CancellationToken ct)
    {
        if (request.DiscountPercent != 0 && !IsAdmin(http.User))
        {
            return ApiProblem.Forbidden("Only an admin can give a customer a discount.");
        }

        var customer = new Customer();
        Apply(customer, request);
        db.Add(customer);
        await db.SaveChangesAsync(ct);

        ETags.Write(http.Response, customer.RowVersion);
        return TypedResults.Created($"/api/customers/{customer.Id}", ToResponse(customer, onlineLogin: null));
    }

    /// <summary>
    /// Needs <c>If-Match</c> with the version that was loaded. A save that lands between the
    /// check and this one fails EF Core's concurrency check, and also answers 412.
    /// </summary>
    private static async Task<Results<Ok<CustomerResponse>, ProblemHttpResult>> UpdateAsync(
        int id, UpdateCustomerRequest request, AppDbContext db, HttpContext http, CancellationToken ct)
    {
        var customer = await db.Customers().SingleOrDefaultAsync(c => c.Id == id, ct);
        if (customer is null)
        {
            return ApiProblem.NotFound("The customer");
        }

        if (ETags.CheckIfMatch(http.Request, customer.RowVersion) is { } versionProblem)
        {
            return versionProblem;
        }

        if (request.DiscountPercent != customer.DiscountPercent && !IsAdmin(http.User))
        {
            return ApiProblem.Forbidden("Only an admin can change a customer's discount.");
        }

        Apply(customer, request);
        customer.IsActive = request.IsActive;
        await db.SaveChangesAsync(ct);

        ETags.Write(http.Response, customer.RowVersion);
        return TypedResults.Ok(await ToResponseAsync(customer, db, ct));
    }

    private static bool IsAdmin(ClaimsPrincipal user) => user.IsInRole(nameof(UserRole.Admin));

    private static void Apply(Customer customer, ICustomerDetails details)
    {
        customer.Name = details.Name.Trim();
        customer.Type = details.Type;
        customer.DiscountPercent = details.DiscountPercent;
        customer.Email = string.IsNullOrWhiteSpace(details.Email) ? null : details.Email.Trim();
        customer.Phone = string.IsNullOrWhiteSpace(details.Phone) ? null : details.Phone.Trim();
    }

    /// <summary>The customer with its online login, read afresh.</summary>
    internal static async Task<CustomerResponse> ToResponseAsync(Customer customer, AppDbContext db, CancellationToken ct) =>
        ToResponse(customer, await db.Users.AsNoTracking()
            .Where(u => u.CustomerId == customer.Id && u.Kind == UserKind.Customer)
            .Select(u => new CustomerOnlineLogin(
                u.Email!,
                u.ClosedAt != null ? CustomerLoginStatus.Closed
                    : u.IsActive ? CustomerLoginStatus.Active
                    : CustomerLoginStatus.Locked))
            .SingleOrDefaultAsync(ct));

    private static CustomerResponse ToResponse(Customer c, CustomerOnlineLogin? onlineLogin) => new(
        c.Id, c.Code, c.Name, c.Type, c.DiscountPercent, c.Email, c.Phone, c.IsActive, ETags.ToVersion(c.RowVersion), onlineLogin);
}
