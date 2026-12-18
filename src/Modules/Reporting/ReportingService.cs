using Ims.Shared.Errors;
using Ims.Shared.Money;
using Ims.Shared.Security;
using Ims.Shared.Time;
using Microsoft.EntityFrameworkCore;

namespace Ims.Modules.Reporting;

public sealed record DailySalesDto(
    DateOnly AdDate,
    string BsDate,
    int InvoiceCount,
    decimal TaxableAmount,
    decimal VatAmount,
    decimal TotalAmount,
    decimal PaidAmount,
    decimal CreditAmount);

public sealed record OutstandingCreditDto(Guid CustomerId, string CustomerName, decimal OutstandingAmount);

public sealed record NegativeStockDto(Guid WarehouseId, string WarehouseName, Guid ProductId, string Sku, string ProductName, decimal Quantity);

public sealed record DashboardDto(
    DateOnly AdDate,
    string BsDate,
    int TodayInvoiceCount,
    decimal TodayTaxableAmount,
    decimal TodayVatAmount,
    decimal TodayTotalAmount,
    decimal OutstandingReceivableTotal,
    int NegativeStockCount,
    IReadOnlyList<NegativeStockDto> NegativeStock);

public sealed record SalesSummaryDto(
    DateTimeOffset? FromUtc,
    DateTimeOffset? ToUtc,
    IReadOnlyList<DailySalesDto> Days,
    int TotalInvoiceCount,
    decimal TotalTaxableAmount,
    decimal TotalVatAmount,
    decimal TotalAmount);

public sealed class ReportingService
{
    private readonly DbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IClock _clock;
    private readonly INepaliCalendar _calendar;

    public ReportingService(DbContext db, ICurrentUser currentUser, IClock clock, INepaliCalendar calendar)
    {
        _db = db;
        _currentUser = currentUser;
        _clock = clock;
        _calendar = calendar;
    }

    public async Task<DashboardDto> GetDashboardAsync(CancellationToken cancellationToken = default)
    {
        Require(Permissions.ReportsRead);
        var now = _clock.UtcNow;
        var today = NepalTime.ToKathmanduDate(now);
        var bsToday = _calendar.FromGregorian(today).ToString();
        var orgId = _currentUser.OrgId!.Value;
        var branchId = _currentUser.BranchId;
        var restrictBranch = branchId.HasValue && !_currentUser.HasPermission(Permissions.AdminManage);
        var branch = branchId ?? Guid.Empty;

        var todayRows = await _db.Set<DailySalesView>().AsNoTracking()
            .Where(v => v.OrgId == orgId && v.AdDate == today && (!restrictBranch || v.BranchId == branch))
            .ToListAsync(cancellationToken);
        var credits = await _db.Set<OutstandingCreditView>().AsNoTracking()
            .Where(v => v.OrgId == orgId)
            .ToListAsync(cancellationToken);
        var negative = await _db.Set<NegativeStockView>().AsNoTracking()
            .Where(v => v.OrgId == orgId && (!restrictBranch || v.BranchId == branch))
            .OrderBy(v => v.ProductName).ThenBy(v => v.WarehouseName)
            .Take(100)
            .ToListAsync(cancellationToken);

        return new DashboardDto(
            today,
            bsToday,
            todayRows.Sum(r => r.InvoiceCount),
            MoneyMath.RoundMoney(todayRows.Sum(r => r.TaxableAmount)),
            MoneyMath.RoundMoney(todayRows.Sum(r => r.VatAmount)),
            MoneyMath.RoundMoney(todayRows.Sum(r => r.TotalAmount)),
            MoneyMath.RoundMoney(credits.Sum(c => c.OutstandingAmount)),
            negative.Count,
            negative.Select(n => new NegativeStockDto(n.WarehouseId, n.WarehouseName, n.ProductId, n.Sku, n.ProductName, n.Quantity)).ToList());
    }

    public async Task<SalesSummaryDto> GetSalesSummaryAsync(DateTimeOffset? fromUtc, DateTimeOffset? toUtc, CancellationToken cancellationToken = default)
    {
        Require(Permissions.ReportsRead);
        if (fromUtc.HasValue && toUtc.HasValue && fromUtc > toUtc)
            throw DomainException.Validation("fromUtc must be before or equal to toUtc.");
        var orgId = _currentUser.OrgId!.Value;
        var branchId = _currentUser.BranchId;
        var restrictBranch = branchId.HasValue && !_currentUser.HasPermission(Permissions.AdminManage);
        var branch = branchId ?? Guid.Empty;

        var fromDate = fromUtc.HasValue ? NepalTime.ToKathmanduDate(fromUtc.Value) : (DateOnly?)null;
        var toDate = toUtc.HasValue ? NepalTime.ToKathmanduDate(toUtc.Value) : (DateOnly?)null;
        var query = _db.Set<DailySalesView>().AsNoTracking()
            .Where(v => v.OrgId == orgId && (!restrictBranch || v.BranchId == branch));
        if (fromDate.HasValue) query = query.Where(v => v.AdDate >= fromDate.Value);
        if (toDate.HasValue) query = query.Where(v => v.AdDate <= toDate.Value);
        var rows = await query.OrderBy(v => v.AdDate).ThenBy(v => v.BranchId).ToListAsync(cancellationToken);

        var grouped = rows.GroupBy(r => new { r.AdDate, r.BsDate })
            .Select(g => new DailySalesDto(
                g.Key.AdDate, g.Key.BsDate, g.Sum(x => x.InvoiceCount),
                MoneyMath.RoundMoney(g.Sum(x => x.TaxableAmount)),
                MoneyMath.RoundMoney(g.Sum(x => x.VatAmount)),
                MoneyMath.RoundMoney(g.Sum(x => x.TotalAmount)),
                MoneyMath.RoundMoney(g.Sum(x => x.PaidAmount)),
                MoneyMath.RoundMoney(g.Sum(x => x.CreditAmount))))
            .OrderBy(x => x.AdDate).ToList();
        return new SalesSummaryDto(fromUtc, toUtc, grouped,
            grouped.Sum(x => x.InvoiceCount),
            MoneyMath.RoundMoney(grouped.Sum(x => x.TaxableAmount)),
            MoneyMath.RoundMoney(grouped.Sum(x => x.VatAmount)),
            MoneyMath.RoundMoney(grouped.Sum(x => x.TotalAmount)));
    }

    private void Require(string permission)
    {
        if (!_currentUser.IsAuthenticated) throw new DomainException(ErrorCodes.Unauthenticated, "Authentication is required.", 401);
        if (!_currentUser.HasPermission(permission)) throw DomainException.Forbidden();
    }
}
