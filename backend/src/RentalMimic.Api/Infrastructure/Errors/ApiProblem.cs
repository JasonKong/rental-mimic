using Microsoft.AspNetCore.Http.HttpResults;

namespace RentalMimic.Api.Infrastructure.Errors;

/// <summary>Builds RFC 9457 ProblemDetails results with the <c>code</c> extension.</summary>
public static class ApiProblem
{
    public const string CodeKey = "code";

    public static ProblemHttpResult Create(int status, string code, string title, string? detail = null)
    {
        var extensions = new Dictionary<string, object?> { [CodeKey] = code };
        return TypedResults.Problem(detail: detail, statusCode: status, title: title, extensions: extensions);
    }

    public static ValidationProblem Validation(IDictionary<string, string[]> errors) =>
        TypedResults.ValidationProblem(
            errors,
            title: "One or more fields are invalid.",
            extensions: new Dictionary<string, object?> { [CodeKey] = ErrorCodes.ValidationFailed });

    public static ValidationProblem Validation(string field, string message) =>
        Validation(new Dictionary<string, string[]> { [field] = [message] });

    public static ProblemHttpResult NotFound(string what) =>
        Create(StatusCodes.Status404NotFound, ErrorCodes.NotFound, $"{what} was not found.");

    public static ProblemHttpResult Forbidden(string? detail = null) =>
        Create(StatusCodes.Status403Forbidden, ErrorCodes.Forbidden, "You may not do this.", detail);

    public static ProblemHttpResult Conflict(string code, string title, string? detail = null) =>
        Create(StatusCodes.Status409Conflict, code, title, detail);

    public static ProblemHttpResult StaleVersion() =>
        Create(
            StatusCodes.Status412PreconditionFailed,
            ErrorCodes.StaleVersion,
            "The record has changed since you loaded it.",
            "Reload it and apply your change again.");

    public static ProblemHttpResult VersionRequired() =>
        Create(
            StatusCodes.Status428PreconditionRequired,
            ErrorCodes.VersionRequired,
            "This update needs an If-Match header.",
            "Send the version you loaded, as returned in the ETag header or the version field.");
}
