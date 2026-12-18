using Ims.Modules.Identity;
using Ims.Shared.Contracts;
using Ims.Shared.Errors;
using Ims.Shared.Security;
using Microsoft.EntityFrameworkCore;

namespace Ims.Modules.Identity;

public sealed class StoreSettingsProvider : IStoreSettingsProvider
{
    private readonly DbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly StoreStateLoader _loader;

    public StoreSettingsProvider(DbContext db, ICurrentUser currentUser, StoreStateLoader loader)
    {
        _db = db;
        _currentUser = currentUser;
        _loader = loader;
    }

    public async Task<StoreSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        var orgId = _currentUser.OrgId ?? throw new DomainException(ErrorCodes.Unauthenticated, "Authentication is required.", 401);
        var state = await _loader.LoadAsync(orgId, cancellationToken);
        return ToSnapshot(state);
    }

    public static StoreSnapshot ToSnapshot(LoadedStoreState state)
    {
        var o = state.Organization;
        var s = state.Settings;
        return new StoreSnapshot(
            new StoreIdentity(o.Id, o.Slug, o.DisplayName, o.LegalName, o.Pan, o.VatRegistered, o.VatNumber, o.Address, o.Phone, o.Email, o.InvoiceHeaderNote, o.LogoUrl),
            new StorePreferences(s.BusinessType, s.PricesVatInclusive, s.DefaultVatRate, s.PaymentMethods.ToList(), s.ReceiptWidthMm, s.DefaultInvoiceSeries, s.AllowNegativeStock),
            o.SetupComplete,
            state.DefaultBranch?.Id,
            state.DefaultWarehouseId);
    }

    public void EnsureInvoiceIdentity(StoreSnapshot snapshot)
    {
        var missing = new List<string>();
        if (!snapshot.SetupComplete) missing.Add("setupComplete");
        if (string.IsNullOrWhiteSpace(snapshot.Identity.DisplayName)) missing.Add("displayName");
        if (string.IsNullOrWhiteSpace(snapshot.Identity.LegalName)) missing.Add("legalName");
        if (string.IsNullOrWhiteSpace(snapshot.Identity.Address)) missing.Add("address");
        if (string.IsNullOrWhiteSpace(snapshot.Identity.Phone)) missing.Add("phone");
        if (snapshot.Identity.VatRegistered && string.IsNullOrWhiteSpace(snapshot.Identity.VatNumber)) missing.Add("vatNumber");
        if (missing.Count > 0)
        {
            throw new DomainException(
                ErrorCodes.MissingBusinessIdentity,
                $"Store identity is incomplete ({string.Join(", ", missing)}). Complete the setup wizard or update settings before issuing invoices.",
                422,
                new Dictionary<string, object?> { ["missingFields"] = missing });
        }
    }
}
