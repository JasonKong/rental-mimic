using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;

namespace RentalMimic.Api.Infrastructure.Errors;

/// <summary>
/// Turns the exceptions the API expects into ProblemDetails. Anything else is left to the
/// default handler, which answers 500 with no exception details.
/// </summary>
public sealed class ApiExceptionHandler(IProblemDetailsService problemDetails) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        var (status, code, title) = exception switch
        {
            DbUpdateConcurrencyException => (
                StatusCodes.Status412PreconditionFailed,
                ErrorCodes.StaleVersion,
                "The record has changed since you loaded it."),
            BadHttpRequestException bad => (
                bad.StatusCode,
                ErrorCodes.ForStatus(bad.StatusCode),
                "The request could not be read."),
            _ => (0, string.Empty, string.Empty),
        };

        if (status == 0)
        {
            return false;
        }

        httpContext.Response.StatusCode = status;
        return await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            Exception = exception,
            ProblemDetails =
            {
                Status = status,
                Title = title,
                Extensions = { [ApiProblem.CodeKey] = code },
            },
        });
    }
}
