namespace RentalMimic.Api.Infrastructure.Errors;

public static class ProblemDetailsSetup
{
    /// <summary>
    /// Every error response is ProblemDetails with a <c>code</c>: endpoint results, unhandled
    /// exceptions, and empty-bodied status codes such as an unknown route (404).
    /// </summary>
    public static IServiceCollection AddApiProblemDetails(this IServiceCollection services)
    {
        services.AddProblemDetails(options =>
        {
            options.CustomizeProblemDetails = context =>
            {
                var problem = context.ProblemDetails;
                problem.Status ??= context.HttpContext.Response.StatusCode;
                if (!problem.Extensions.ContainsKey(ApiProblem.CodeKey))
                {
                    problem.Extensions[ApiProblem.CodeKey] = ErrorCodes.ForStatus(problem.Status.Value);
                }
            };
        });
        services.AddExceptionHandler<ApiExceptionHandler>();
        return services;
    }
}
