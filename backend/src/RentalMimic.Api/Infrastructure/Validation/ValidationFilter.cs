using FluentValidation;
using FluentValidation.Results;
using RentalMimic.Api.Infrastructure.Errors;

namespace RentalMimic.Api.Infrastructure.Validation;

/// <summary>Validates the endpoint argument of type <typeparamref name="T"/> with FluentValidation.</summary>
public sealed class ValidationFilter<T>(IValidator<T> validator) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var argument = context.Arguments.OfType<T>().FirstOrDefault();
        if (argument is null)
        {
            return await next(context);
        }

        var result = await validator.ValidateAsync(argument, context.HttpContext.RequestAborted);
        return result.IsValid ? await next(context) : ApiProblem.Validation(ToErrors(result));
    }

    /// <summary>Field errors keyed by camelCase JSON path, for example <c>openingHours[0].opensAt</c>.</summary>
    public static Dictionary<string, string[]> ToErrors(ValidationResult result) =>
        result.Errors
            .GroupBy(e => JsonPath.ToCamelCase(e.PropertyName))
            .ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).Distinct().ToArray());
}

public static class ValidationEndpointExtensions
{
    public static RouteHandlerBuilder WithValidation<T>(this RouteHandlerBuilder builder) =>
        builder.AddEndpointFilter<ValidationFilter<T>>().ProducesValidationProblem();
}

public static class JsonPath
{
    /// <summary>Converts a .NET property path (<c>OpeningHours[0].OpensAt</c>) to camelCase.</summary>
    public static string ToCamelCase(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return path;
        }

        var segments = path.Split('.');
        for (var i = 0; i < segments.Length; i++)
        {
            var segment = segments[i];
            if (segment.Length > 0 && char.IsUpper(segment[0]))
            {
                segments[i] = char.ToLowerInvariant(segment[0]) + segment[1..];
            }
        }

        return string.Join('.', segments);
    }
}
