namespace Ims.Shared.Errors;

public static class ErrorCodes
{
    public const string ValidationFailed = "validation_failed";
    public const string NotFound = "not_found";
    public const string Conflict = "conflict";
    public const string Forbidden = "forbidden";
    public const string Unauthenticated = "unauthenticated";
    public const string SetupRequired = "setup_required";
    public const string SetupAlreadyComplete = "setup_already_complete";
    public const string MissingBusinessIdentity = "missing_business_identity";
    public const string InvalidBsDate = "invalid_bs_date";
    public const string BsDateOutOfRange = "bs_date_out_of_range";
    public const string IdempotencyConflict = "idempotency_conflict";
    public const string ReauthRequired = "reauth_required";
    public const string InvalidPin = "invalid_pin";
    public const string InvalidCredentials = "invalid_credentials";
    public const string InvalidRefreshToken = "invalid_refresh_token";
    public const string RefreshTokenReused = "refresh_token_reused";
    public const string ProductUnavailable = "product_unavailable";
    public const string InvalidDocumentNumber = "invalid_document_number";
    public const string NumberBlockExhausted = "number_block_exhausted";
    public const string InvalidState = "invalid_state";
    public const string RateLimited = "rate_limited";
    public const string OrganizationNotConfigured = "organization_not_configured";
    public const string InsufficientStock = "insufficient_stock";
    public const string CreditLimitExceeded = "credit_limit_exceeded";
}

/// <summary>
/// Expected domain failure. The API translates this into an RFC 7807 ProblemDetails response.
/// </summary>
public sealed class DomainException : Exception
{
    public string Code { get; }
    public int StatusCode { get; }
    public IReadOnlyDictionary<string, object?>? Details { get; }

    public DomainException(string code, string message, int statusCode = 400, IReadOnlyDictionary<string, object?>? details = null, Exception? inner = null)
        : base(message, inner)
    {
        Code = code;
        StatusCode = statusCode;
        Details = details;
    }

    public static DomainException NotFound(string what, object? id = null) =>
        new(ErrorCodes.NotFound, $"{what} was not found.", 404, id is null ? null : new Dictionary<string, object?> { ["id"] = id.ToString() });

    public static DomainException Forbidden(string message = "You do not have permission to perform this action.") =>
        new(ErrorCodes.Forbidden, message, 403);

    public static DomainException Validation(string message, IReadOnlyDictionary<string, object?>? details = null) =>
        new(ErrorCodes.ValidationFailed, message, 400, details);

    public static DomainException Conflict(string message, string code = ErrorCodes.Conflict) =>
        new(code, message, 409);
}
