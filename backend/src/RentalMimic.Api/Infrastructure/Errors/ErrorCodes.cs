namespace RentalMimic.Api.Infrastructure.Errors;

/// <summary>The machine-readable <c>code</c> carried by every ProblemDetails response.</summary>
public static class ErrorCodes
{
    public const string BadRequest = "BAD_REQUEST";
    public const string ValidationFailed = "VALIDATION_FAILED";
    public const string Unauthenticated = "UNAUTHENTICATED";
    public const string Forbidden = "FORBIDDEN";
    public const string NotFound = "NOT_FOUND";
    public const string MethodNotAllowed = "METHOD_NOT_ALLOWED";
    public const string Conflict = "CONFLICT";
    public const string NotAvailable = "NOT_AVAILABLE";
    public const string InvalidTransition = "INVALID_TRANSITION";
    public const string NoPrice = "NO_PRICE";
    public const string Unsettled = "UNSETTLED";
    public const string PriceChanged = "PRICE_CHANGED";
    public const string StaleVersion = "STALE_VERSION";
    public const string IdempotencyKeyReused = "IDEMPOTENCY_KEY_REUSED";
    public const string UnsupportedMediaType = "UNSUPPORTED_MEDIA_TYPE";
    public const string VersionRequired = "VERSION_REQUIRED";
    public const string TooManyRequests = "TOO_MANY_REQUESTS";
    public const string PaymentUnavailable = "PAYMENT_UNAVAILABLE";
    public const string InternalError = "INTERNAL_ERROR";

    /// <summary>The default code for a status, used when an endpoint did not set one.</summary>
    public static string ForStatus(int status) => status switch
    {
        StatusCodes.Status400BadRequest => BadRequest,
        StatusCodes.Status401Unauthorized => Unauthenticated,
        StatusCodes.Status403Forbidden => Forbidden,
        StatusCodes.Status404NotFound => NotFound,
        StatusCodes.Status405MethodNotAllowed => MethodNotAllowed,
        StatusCodes.Status409Conflict => Conflict,
        StatusCodes.Status412PreconditionFailed => StaleVersion,
        StatusCodes.Status415UnsupportedMediaType => UnsupportedMediaType,
        StatusCodes.Status428PreconditionRequired => VersionRequired,
        >= 500 => InternalError,
        _ => "ERROR",
    };
}
