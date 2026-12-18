using Ims.Shared.Events;

namespace Ims.Shared.Contracts;

/// <summary>Runtime store identity and preferences. Never seeded with real business values.</summary>
public sealed record StoreIdentity(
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

public sealed record StorePreferences(
    string BusinessType,
    bool PricesVatInclusive,
    decimal DefaultVatRate,
    IReadOnlyList<string> EnabledPaymentMethods,
    int ReceiptWidthMm,
    string DefaultInvoiceSeries,
    bool AllowNegativeStock);

public sealed record StoreSnapshot(
    StoreIdentity Identity,
    StorePreferences Preferences,
    bool SetupComplete,
    Guid? DefaultBranchId,
    Guid? DefaultWarehouseId);

public sealed record BranchInfo(Guid Id, string Name, string Code, bool IsDefault, bool IsActive);

public interface IBranchDirectory
{
    Task<bool> ExistsAsync(Guid branchId, CancellationToken cancellationToken = default);
    Task<Guid?> GetDefaultBranchIdAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<BranchInfo>> ListAsync(bool includeInactive = false, CancellationToken cancellationToken = default);
}

public interface IStoreSettingsProvider
{
    Task<StoreSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default);

    /// <summary>Throws a clear domain error listing the missing fields required to issue a tax invoice/receipt.</summary>
    void EnsureInvoiceIdentity(StoreSnapshot snapshot);
}
