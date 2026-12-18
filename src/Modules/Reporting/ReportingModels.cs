using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ims.Modules.Reporting;

/// <summary>Keyless read model mapped to reporting.v_daily_sales (security_invoker view; underlying RLS applies).</summary>
public sealed class DailySalesView
{
    public Guid OrgId { get; set; }
    public Guid BranchId { get; set; }
    public DateOnly AdDate { get; set; }
    public string BsDate { get; set; } = string.Empty;
    public int InvoiceCount { get; set; }
    public decimal TaxableAmount { get; set; }
    public decimal VatAmount { get; set; }
    public decimal TotalAmount { get; set; }
    public decimal PaidAmount { get; set; }
    public decimal CreditAmount { get; set; }
}

public sealed class OutstandingCreditView
{
    public Guid OrgId { get; set; }
    public Guid CustomerId { get; set; }
    public string CustomerName { get; set; } = string.Empty;
    public decimal OutstandingAmount { get; set; }
}

public sealed class NegativeStockView
{
    public Guid OrgId { get; set; }
    public Guid BranchId { get; set; }
    public Guid WarehouseId { get; set; }
    public string WarehouseName { get; set; } = string.Empty;
    public Guid ProductId { get; set; }
    public string Sku { get; set; } = string.Empty;
    public string ProductName { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
}

internal sealed class DailySalesViewConfiguration : IEntityTypeConfiguration<DailySalesView>
{
    public void Configure(EntityTypeBuilder<DailySalesView> b)
    {
        b.HasNoKey();
        b.ToView("v_daily_sales", "reporting");
        b.Property(x => x.OrgId).HasColumnName("org_id");
        b.Property(x => x.BranchId).HasColumnName("branch_id");
        b.Property(x => x.AdDate).HasColumnName("ad_date");
        b.Property(x => x.BsDate).HasColumnName("bs_date");
        b.Property(x => x.InvoiceCount).HasColumnName("invoice_count");
        b.Property(x => x.TaxableAmount).HasColumnName("taxable_amount");
        b.Property(x => x.VatAmount).HasColumnName("vat_amount");
        b.Property(x => x.TotalAmount).HasColumnName("total_amount");
        b.Property(x => x.PaidAmount).HasColumnName("paid_amount");
        b.Property(x => x.CreditAmount).HasColumnName("credit_amount");
    }
}

internal sealed class OutstandingCreditViewConfiguration : IEntityTypeConfiguration<OutstandingCreditView>
{
    public void Configure(EntityTypeBuilder<OutstandingCreditView> b)
    {
        b.HasNoKey();
        b.ToView("v_outstanding_credit", "reporting");
        b.Property(x => x.OrgId).HasColumnName("org_id");
        b.Property(x => x.CustomerId).HasColumnName("customer_id");
        b.Property(x => x.CustomerName).HasColumnName("customer_name");
        b.Property(x => x.OutstandingAmount).HasColumnName("outstanding_amount");
    }
}

internal sealed class NegativeStockViewConfiguration : IEntityTypeConfiguration<NegativeStockView>
{
    public void Configure(EntityTypeBuilder<NegativeStockView> b)
    {
        b.HasNoKey();
        b.ToView("v_negative_stock", "reporting");
        b.Property(x => x.OrgId).HasColumnName("org_id");
        b.Property(x => x.BranchId).HasColumnName("branch_id");
        b.Property(x => x.WarehouseId).HasColumnName("warehouse_id");
        b.Property(x => x.WarehouseName).HasColumnName("warehouse_name");
        b.Property(x => x.ProductId).HasColumnName("product_id");
        b.Property(x => x.Sku).HasColumnName("sku");
        b.Property(x => x.ProductName).HasColumnName("product_name");
        b.Property(x => x.Quantity).HasColumnName("quantity");
    }
}

public static class ReportingModelConfiguration
{
    public static void Apply(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfiguration(new DailySalesViewConfiguration());
        modelBuilder.ApplyConfiguration(new OutstandingCreditViewConfiguration());
        modelBuilder.ApplyConfiguration(new NegativeStockViewConfiguration());
    }
}
