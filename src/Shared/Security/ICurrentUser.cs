namespace Ims.Shared.Security;

public static class Permissions
{
    public const string AdminManage = "admin.manage";
    public const string CatalogRead = "catalog.read";
    public const string CatalogManage = "catalog.manage";
    public const string InventoryRead = "inventory.read";
    public const string InventoryAdjust = "inventory.adjust";
    public const string SalesSell = "sales.sell";
    public const string SalesRead = "sales.read";
    public const string SalesVoid = "sales.void";
    public const string SalesPriceOverride = "sales.price_override";
    public const string PurchaseRead = "purchase.read";
    public const string PurchaseManage = "purchase.manage";
    public const string AccountingRead = "accounting.read";
    public const string ReportsRead = "reports.read";
    public const string SyncManage = "sync.manage";

    public static readonly IReadOnlyList<string> All = new[]
    {
        AdminManage, CatalogRead, CatalogManage, InventoryRead, InventoryAdjust,
        SalesSell, SalesRead, SalesVoid, SalesPriceOverride, PurchaseRead, PurchaseManage,
        AccountingRead, ReportsRead, SyncManage
    };

    public const string RoleAdmin = "admin";
    public const string RoleManager = "manager";
    public const string RoleCashier = "cashier";

    public static IReadOnlyList<string> ForRole(string role) => role switch
    {
        RoleAdmin => All,
        RoleManager => new[]
        {
            CatalogRead, CatalogManage, InventoryRead, InventoryAdjust, SalesSell, SalesRead,
            SalesVoid, SalesPriceOverride, PurchaseRead, PurchaseManage, AccountingRead, ReportsRead, SyncManage
        },
        RoleCashier => new[] { CatalogRead, SalesSell, SalesRead, SyncManage },
        _ => Array.Empty<string>()
    };
}

public interface ICurrentUser
{
    bool IsAuthenticated { get; }
    Guid? UserId { get; }
    Guid? OrgId { get; }
    Guid? BranchId { get; }
    Guid? DeviceId { get; }
    string? Email { get; }
    string? FullName { get; }
    IReadOnlySet<string> Permissions { get; }
    string? IpAddress { get; }
    string? UserAgent { get; }
    bool HasPermission(string permission);
}
