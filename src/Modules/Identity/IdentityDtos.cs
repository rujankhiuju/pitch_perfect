namespace Ims.Modules.Identity;

public sealed record LoginRequest(string OrganizationSlug, string Email, string Password);

public sealed record RefreshRequest(string RefreshToken);

public sealed record LogoutRequest(string RefreshToken);

public sealed record AuthUserDto(
    Guid Id,
    Guid OrgId,
    Guid? DefaultBranchId,
    string Email,
    string FullName,
    string Role,
    IReadOnlyList<string> Permissions);

public sealed record StoreIdentityDto(
    Guid OrgId,
    string Slug,
    string? DisplayName,
    string? LegalName,
    string? Pan,
    bool VatRegistered,
    string? VatNumber,
    string? Address,
    string? Phone,
    string? Email,
    string? InvoiceHeaderNote,
    string? LogoUrl);

public sealed record StorePreferencesDto(
    string BusinessType,
    bool PricesVatInclusive,
    decimal DefaultVatRate,
    IReadOnlyList<string> EnabledPaymentMethods,
    int ReceiptWidthMm,
    string DefaultInvoiceSeries,
    bool AllowNegativeStock);

public sealed record StoreStateDto(
    StoreIdentityDto Identity,
    StorePreferencesDto Preferences,
    bool SetupComplete,
    Guid? DefaultBranchId,
    Guid? DefaultWarehouseId,
    string? DefaultBranchName,
    string? DefaultBranchCode,
    string? DefaultWarehouseName);

public sealed record LoginResponse(
    string AccessToken,
    string RefreshToken,
    int ExpiresInSeconds,
    AuthUserDto User,
    bool SetupRequired,
    StoreStateDto Store);

public sealed record MeResponse(
    AuthUserDto User,
    bool SetupRequired,
    StoreStateDto Store);

public sealed record VerifyPinRequest(string Pin);

public sealed record ReauthResponse(string ReauthToken, int ExpiresInSeconds);

public sealed record IdentityInput(
    string DisplayName,
    string LegalName,
    string? Pan,
    bool VatRegistered,
    string? VatNumber,
    string Address,
    string Phone,
    string? Email,
    string? InvoiceHeaderNote,
    string? LogoUrl);

public sealed record PreferencesInput(
    string BusinessType,
    bool PricesVatInclusive,
    decimal DefaultVatRate,
    IReadOnlyList<string> EnabledPaymentMethods,
    int ReceiptWidthMm,
    string DefaultInvoiceSeries,
    bool AllowNegativeStock);

public sealed record DefaultsInput(
    string BranchName,
    string BranchCode,
    string WarehouseName,
    bool AllowNegativeStock);

public sealed record CompleteSetupRequest(
    IdentityInput Identity,
    PreferencesInput Preferences,
    DefaultsInput Defaults);

public sealed record UpdateSettingsRequest(
    IdentityInput Identity,
    PreferencesInput Preferences);
