using Ims.Modules.Identity;
using Ims.Shared.Contracts;
using Ims.Shared.Errors;
using Microsoft.EntityFrameworkCore;

namespace Ims.Modules.Identity;

public sealed record LoadedStoreState(Organization Organization, StoreSettings Settings, Branch? DefaultBranch, Guid? DefaultWarehouseId, StoreStateDto Dto);

public sealed class StoreStateLoader
{
    private readonly DbContext _db;
    private readonly IDefaultWarehouseProvisioner _warehouses;

    public StoreStateLoader(DbContext db, IDefaultWarehouseProvisioner warehouses)
    {
        _db = db;
        _warehouses = warehouses;
    }

    public async Task<LoadedStoreState> LoadAsync(Guid orgId, CancellationToken cancellationToken = default)
    {
        var org = await _db.Set<Organization>().SingleOrDefaultAsync(o => o.Id == orgId, cancellationToken)
                  ?? throw new DomainException(ErrorCodes.OrganizationNotConfigured, "Organization is not configured.", 404);

        var settings = await _db.Set<StoreSettings>().SingleOrDefaultAsync(s => s.OrgId == orgId, cancellationToken)
                       ?? new StoreSettings { OrgId = orgId };

        var branch = await _db.Set<Branch>()
            .Where(b => b.OrgId == orgId && b.IsActive)
            .OrderByDescending(b => b.IsDefault)
            .ThenBy(b => b.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        var warehouseId = await _warehouses.GetDefaultWarehouseIdForOrgAsync(orgId, branch?.Id, cancellationToken);
        var dto = new StoreStateDto(
            new StoreIdentityDto(org.Id, org.Slug, org.DisplayName, org.LegalName, org.Pan, org.VatRegistered, org.VatNumber,
                org.Address, org.Phone, org.Email, org.InvoiceHeaderNote, org.LogoUrl),
            new StorePreferencesDto(settings.BusinessType, settings.PricesVatInclusive, settings.DefaultVatRate,
                settings.PaymentMethods.ToList(), settings.ReceiptWidthMm, settings.DefaultInvoiceSeries, settings.AllowNegativeStock),
            org.SetupComplete,
            branch?.Id,
            warehouseId,
            branch?.Name,
            branch?.Code,
            null);

        return new LoadedStoreState(org, settings, branch, warehouseId, dto);
    }
}
