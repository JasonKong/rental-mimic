using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.OpenApi;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Infrastructure.Idempotency;

namespace RentalMimic.Api.Infrastructure.OpenApi;

/// <summary>Marks an endpoint whose success response carries the record's version in an <c>ETag</c> header.</summary>
public sealed class WritesETagMetadata;

/// <summary>Marks an endpoint that needs <c>If-Match</c> with the version that was loaded.</summary>
public sealed class RequiresIfMatchMetadata;

public static class OpenApiSetup
{
    public const string ProblemContentType = "application/problem+json";

    /// <summary>
    /// The OpenAPI document. The build writes it to <c>openapi/rental-mimic.json</c>, and orval
    /// turns it into the frontend client, so everything the client relies on must be in it.
    /// </summary>
    public static IServiceCollection AddApiDocument(this IServiceCollection services) =>
        services.AddOpenApi(options =>
        {
            options.AddDocumentTransformer((document, _, _) =>
            {
                document.Info = new OpenApiInfo
                {
                    Title = "rental-mimic API",
                    Version = "v1",
                    Description = "Back office API for a made-up equipment rental company. Errors are ProblemDetails with a code.",
                };
                document.Servers = [];
                return Task.CompletedTask;
            });
            options.AddSchemaTransformer((schema, context, _) =>
            {
                if (typeof(ProblemDetails).IsAssignableFrom(context.JsonTypeInfo.Type))
                {
                    schema.Properties ??= new Dictionary<string, IOpenApiSchema>();
                    schema.Properties[ApiProblem.CodeKey] = new OpenApiSchema
                    {
                        Type = JsonSchemaType.String,
                        Description = "A stable error code, such as VALIDATION_FAILED or STALE_VERSION.",
                    };
                    schema.Required ??= new HashSet<string>();
                    schema.Required.Add(ApiProblem.CodeKey);
                }

                return Task.CompletedTask;
            });
            options.AddOperationTransformer((operation, context, _) =>
            {
                var metadata = context.Description.ActionDescriptor.EndpointMetadata;
                if (metadata.OfType<WritesETagMetadata>().Any())
                {
                    AddETagHeader(operation);
                }

                if (metadata.OfType<RequiresIfMatchMetadata>().Any())
                {
                    operation.Parameters ??= [];
                    operation.Parameters.Add(new OpenApiParameter
                    {
                        Name = "If-Match",
                        In = ParameterLocation.Header,
                        Required = true,
                        Description = "The version that was loaded, as a strong ETag: the version field in double quotes.",
                        Schema = new OpenApiSchema { Type = JsonSchemaType.String },
                    });
                }

                if (metadata.OfType<IdempotentMetadata>().Any())
                {
                    operation.Parameters ??= [];
                    operation.Parameters.Add(new OpenApiParameter
                    {
                        Name = IdempotencyKeys.HeaderName,
                        In = ParameterLocation.Header,
                        Required = false,
                        Description = "A key of 1 to 100 visible ASCII characters that makes the request safe to send again. "
                            + "A repeat with the same key and request gets the first response again; the same key with a "
                            + "different request answers 422. Keys are kept for 24 hours.",
                        Schema = new OpenApiSchema { Type = JsonSchemaType.String, MaxLength = 100 },
                    });
                }

                return Task.CompletedTask;
            });
        });

    /// <summary>Every endpoint that needs a signed-in user can answer 401.</summary>
    public static TBuilder ProducesUnauthenticatedWhenSignInRequired<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder
    {
        builder.Finally(endpoint =>
        {
            if (!endpoint.Metadata.OfType<IAllowAnonymous>().Any())
            {
                endpoint.Metadata.Add(new ProducesResponseTypeMetadata(
                    StatusCodes.Status401Unauthorized, typeof(ProblemDetails), [ProblemContentType]));
            }
        });
        return builder;
    }

    public static RouteHandlerBuilder WritesETag(this RouteHandlerBuilder builder) =>
        builder.WithMetadata(new WritesETagMetadata());

    /// <summary>Needs <c>If-Match</c>: 428 without it, 412 when it is stale.</summary>
    public static RouteHandlerBuilder RequiresIfMatch(this RouteHandlerBuilder builder) =>
        builder
            .WithMetadata(new RequiresIfMatchMetadata())
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

    private static void AddETagHeader(OpenApiOperation operation)
    {
        foreach (var (status, response) in operation.Responses ?? [])
        {
            if (status.StartsWith('2') && response is OpenApiResponse concrete)
            {
                concrete.Headers ??= new Dictionary<string, IOpenApiHeader>();
                concrete.Headers["ETag"] = new OpenApiHeader
                {
                    Description = "The record's version as a strong ETag. Send it back in If-Match to update.",
                    Schema = new OpenApiSchema { Type = JsonSchemaType.String },
                };
            }
        }
    }
}
