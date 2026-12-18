using System.Net.Mail;
using System.Text.RegularExpressions;
using Ims.Modules.Identity;
using Ims.Shared.Contracts;
using Ims.Shared.Documents;
using Ims.Shared.Errors;
using Ims.Shared.Security;
using Ims.Shared.Time;
using Microsoft.EntityFrameworkCore;

namespace Ims.Modules.Identity;

public sealed partial class SetupAndSettingsService
{
    private static readonly HashSet<string> BusinessTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "retail", "grocery", "pharmacy", "hardware", "electronics", "other"
    };

    private readonly DbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly StoreStateLoader _loader;
    private readonly IDefaultWarehouseProvisioner _warehouses;
    private readonly IClock _clock;

    public SetupAndSettingsService(
        DbContext db,
        ICurrentUser currentUser,
        StoreStateLoader loader,
        IDefaultWarehouseProvisioner warehouses,
        IClock clock)
    {
        _db = db;
        _currentUser = currentUser;
        _loader = loader;
        _warehouses = warehouses;
        _clock = clock;
    }

    public async Task<StoreStateDto> GetSetupStateAsync(CancellationToken cancellationToken = default)
    {
        var orgId = RequireOrgId();
        var state = await _loader.LoadAsync(orgId, cancellationToken);
        return state.Dto;
    }

    public async Task<StoreStateDto> CompleteSetupAsync(CompleteSetupRequest request, CancellationToken cancellationToken = default)
    {
        RequirePermission(Permissions.AdminManage);
        var orgId = RequireOrgId();
        var state = await _loader.LoadAsync(orgId, cancellationToken);
        var org = state.Organization;
        if (org.SetupComplete)
            throw new DomainException(ErrorCodes.SetupAlreadyComplete, "Initial setup has already been completed. Use the settings endpoint to change store details.", 409);

        ValidateIdentity(request.Identity);
        ValidatePreferences(request.Preferences);
        var branchName = RequireText(request.Defaults.BranchName, "Default branch name", 200);
        var branchCode = NormalizeBranchCode(request.Defaults.BranchCode);
        var warehouseName = RequireText(request.Defaults.WarehouseName, "Default warehouse name", 200);
        var now = _clock.UtcNow;

        ApplyIdentity(org, request.Identity);
        org.SetupComplete = true;
        org.UpdatedAt = now;

        var settings = state.Settings;
        if (settings.CreatedAt == default)
        {
            settings.CreatedAt = now;
            _db.Set<StoreSettings>().Add(settings);
        }
        ApplyPreferences(settings, request.Preferences, request.Defaults.AllowNegativeStock);
        settings.UpdatedAt = now;

        var branch = new Branch
        {
            OrgId = orgId,
            Name = branchName,
            Code = branchCode,
            IsDefault = true,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now
        };
        _db.Set<Branch>().Add(branch);
        await _db.SaveChangesAsync(cancellationToken);

        await _warehouses.EnsureDefaultAsync(branch.Id, warehouseName, request.Defaults.AllowNegativeStock, cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);

        var updated = await _loader.LoadAsync(orgId, cancellationToken);
        return updated.Dto;
    }

    public async Task<StoreStateDto> UpdateSettingsAsync(UpdateSettingsRequest request, CancellationToken cancellationToken = default)
    {
        RequirePermission(Permissions.AdminManage);
        var orgId = RequireOrgId();
        var state = await _loader.LoadAsync(orgId, cancellationToken);
        ValidateIdentity(request.Identity);
        ValidatePreferences(request.Preferences);

        var now = _clock.UtcNow;
        ApplyIdentity(state.Organization, request.Identity);
        state.Organization.UpdatedAt = now;

        var settings = state.Settings;
        if (settings.CreatedAt == default)
        {
            settings.CreatedAt = now;
            _db.Set<StoreSettings>().Add(settings);
        }
        ApplyPreferences(settings, request.Preferences, request.Preferences.AllowNegativeStock);
        settings.UpdatedAt = now;
        await _db.SaveChangesAsync(cancellationToken);

        var updated = await _loader.LoadAsync(orgId, cancellationToken);
        return updated.Dto;
    }

    private static void ApplyIdentity(Organization org, IdentityInput input)
    {
        org.DisplayName = input.DisplayName.Trim();
        org.LegalName = input.LegalName.Trim();
        org.Pan = NormalizeOptional(input.Pan);
        org.VatRegistered = input.VatRegistered;
        org.VatNumber = input.VatRegistered ? NormalizeOptional(input.VatNumber) : null;
        org.Address = input.Address.Trim();
        org.Phone = input.Phone.Trim();
        org.Email = NormalizeOptional(input.Email);
        org.InvoiceHeaderNote = NormalizeOptional(input.InvoiceHeaderNote);
        org.LogoUrl = NormalizeOptional(input.LogoUrl);
    }

    private static void ApplyPreferences(StoreSettings settings, PreferencesInput input, bool allowNegativeStock)
    {
        settings.BusinessType = input.BusinessType.Trim().ToLowerInvariant();
        settings.PricesVatInclusive = input.PricesVatInclusive;
        settings.DefaultVatRate = input.DefaultVatRate;
        settings.PaymentMethods = input.EnabledPaymentMethods.Select(m => m.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        settings.ReceiptWidthMm = input.ReceiptWidthMm;
        settings.DefaultInvoiceSeries = input.DefaultInvoiceSeries.Trim().ToUpperInvariant();
        settings.AllowNegativeStock = allowNegativeStock;
    }

    private static void ValidateIdentity(IdentityInput input)
    {
        if (input is null) throw DomainException.Validation("Identity section is required.");
        RequireText(input.DisplayName, "Display name", 200);
        RequireText(input.LegalName, "Legal name", 200);
        RequireText(input.Address, "Address", 500);
        RequireText(input.Phone, "Phone", 40);

        if (!string.IsNullOrWhiteSpace(input.Email) && !MailAddress.TryCreate(input.Email.Trim(), out _))
            throw DomainException.Validation("Email address is not valid.");
        if (!string.IsNullOrWhiteSpace(input.Email) && input.Email.Trim().Length > 200)
            throw DomainException.Validation("Email address is too long.");
        if (!string.IsNullOrWhiteSpace(input.Pan) && !PanPattern().IsMatch(input.Pan.Trim()))
            throw DomainException.Validation("PAN must be 3-30 characters (letters, digits or hyphen).");
        // TODO(open-legal): exact PAN/VAT number formats and whether PAN is mandatory on invoices must be confirmed.
        if (input.VatRegistered)
        {
            var vat = RequireText(input.VatNumber, "VAT number (required when VAT registered)", 30);
            if (!PanPattern().IsMatch(vat))
                throw DomainException.Validation("VAT number must be 3-30 characters (letters, digits or hyphen).");
        }
        if (!string.IsNullOrWhiteSpace(input.InvoiceHeaderNote) && input.InvoiceHeaderNote.Trim().Length > 500)
            throw DomainException.Validation("Invoice header note must be 500 characters or fewer.");
        if (!string.IsNullOrWhiteSpace(input.LogoUrl))
        {
            var logo = input.LogoUrl.Trim();
            var valid = logo.Length <= 1000 &&
                        (Uri.TryCreate(logo, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
                         || logo.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase));
            if (!valid) throw DomainException.Validation("Logo must be an http(s) URL or an image data URL.");
        }
    }

    private static void ValidatePreferences(PreferencesInput input)
    {
        if (input is null) throw DomainException.Validation("Preferences section is required.");
        if (!BusinessTypes.Contains(input.BusinessType?.Trim() ?? string.Empty))
            throw DomainException.Validation("Business type must be one of: retail, grocery, pharmacy, hardware, electronics, other.");
        if (input.DefaultVatRate < 0m || input.DefaultVatRate > 100m)
            throw DomainException.Validation("Default VAT rate must be between 0 and 100.");
        if (input.DefaultVatRate != Ims.Shared.Money.MoneyMath.RoundRate(input.DefaultVatRate))
            throw DomainException.Validation("Default VAT rate supports at most 2 decimal places.");
        if (input.EnabledPaymentMethods is null || input.EnabledPaymentMethods.Count == 0)
            throw DomainException.Validation("Enable at least one payment method.");
        if (input.EnabledPaymentMethods.Count > 10)
            throw DomainException.Validation("At most 10 payment methods can be enabled.");
        foreach (var method in input.EnabledPaymentMethods)
        {
            var m = method?.Trim() ?? string.Empty;
            if (m.Length is < 2 or > 30)
                throw DomainException.Validation("Each payment method name must be 2-30 characters.");
        }
        if (input.ReceiptWidthMm is not (58 or 80))
            throw DomainException.Validation("Receipt width must be 58mm or 80mm.");
        if (!DocumentNumberFormatter.IsValidSeries(input.DefaultInvoiceSeries?.Trim().ToUpperInvariant()))
            throw DomainException.Validation("Default invoice series must be 1-10 uppercase letters or digits.");
    }

    private static string NormalizeBranchCode(string? value)
    {
        var code = (value ?? string.Empty).Trim().ToUpperInvariant();
        if (!BranchCodePattern().IsMatch(code))
            throw DomainException.Validation("Branch code must be 2-10 uppercase letters or digits.");
        return code;
    }

    private static string RequireText(string? value, string label, int maxLength)
    {
        var text = (value ?? string.Empty).Trim();
        if (text.Length == 0) throw DomainException.Validation($"{label} is required.");
        if (text.Length > maxLength) throw DomainException.Validation($"{label} must be at most {maxLength} characters.");
        return text;
    }

    private static string? NormalizeOptional(string? value)
    {
        var text = value?.Trim();
        return string.IsNullOrEmpty(text) ? null : text;
    }

    private Guid RequireOrgId() =>
        _currentUser.OrgId ?? throw new DomainException(ErrorCodes.Unauthenticated, "Authentication is required.", 401);

    private void RequirePermission(string permission)
    {
        if (!_currentUser.IsAuthenticated)
            throw new DomainException(ErrorCodes.Unauthenticated, "Authentication is required.", 401);
        if (!_currentUser.HasPermission(permission))
            throw DomainException.Forbidden();
    }

    [GeneratedRegex("^[A-Za-z0-9-]{3,30}$", RegexOptions.CultureInvariant)]
    private static partial Regex PanPattern();

    [GeneratedRegex("^[A-Z0-9]{2,10}$", RegexOptions.CultureInvariant)]
    private static partial Regex BranchCodePattern();
}
