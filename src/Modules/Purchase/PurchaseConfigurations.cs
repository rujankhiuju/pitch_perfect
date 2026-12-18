using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ims.Modules.Purchase;

internal sealed class SupplierConfiguration : IEntityTypeConfiguration<Supplier>
{
    public void Configure(EntityTypeBuilder<Supplier> b)
    {
        b.ToTable("suppliers", "purchase");
        b.HasKey(x => x.Id);
        b.Property(x => x.Name).IsRequired().HasMaxLength(200);
        b.Property(x => x.Phone).HasMaxLength(40);
        b.Property(x => x.Email).HasMaxLength(200);
        b.Property(x => x.Address).HasMaxLength(500);
        b.Property(x => x.Pan).HasMaxLength(30);
        b.HasIndex(x => new { x.OrgId, x.Name });
    }
}

internal sealed class PurchaseBillConfiguration : IEntityTypeConfiguration<PurchaseBill>
{
    public void Configure(EntityTypeBuilder<PurchaseBill> b)
    {
        b.ToTable("purchase_bills", "purchase");
        b.HasKey(x => x.Id);
        b.Property(x => x.SupplierInvoiceNumber).HasMaxLength(100);
        b.Property(x => x.Series).IsRequired().HasMaxLength(10);
        b.Property(x => x.FiscalYear).IsRequired().HasMaxLength(10);
        b.Property(x => x.DocumentNumber).IsRequired().HasMaxLength(40);
        b.Property(x => x.BsDate).IsRequired().HasMaxLength(10);
        b.Property(x => x.Status).IsRequired().HasMaxLength(20);
        b.Property(x => x.Notes).HasMaxLength(500);
        b.Property(x => x.TaxableAmount).HasPrecision(18, 2);
        b.Property(x => x.VatAmount).HasPrecision(18, 2);
        b.Property(x => x.TotalAmount).HasPrecision(18, 2);
        b.Property(x => x.PaidAmount).HasPrecision(18, 2);
        b.HasIndex(x => new { x.OrgId, x.BranchId, x.Series, x.FiscalYear, x.DocumentNumber }).IsUnique();
        b.HasIndex(x => new { x.OrgId, x.OccurredAtUtc });
        b.HasIndex(x => new { x.OrgId, x.SupplierId });
    }
}

internal sealed class PurchaseBillLineConfiguration : IEntityTypeConfiguration<PurchaseBillLine>
{
    public void Configure(EntityTypeBuilder<PurchaseBillLine> b)
    {
        b.ToTable("purchase_bill_lines", "purchase");
        b.HasKey(x => x.Id);
        b.Property(x => x.Description).IsRequired().HasMaxLength(200);
        b.Property(x => x.Quantity).HasPrecision(18, 4);
        b.Property(x => x.UnitCost).HasPrecision(18, 4);
        b.Property(x => x.DiscountAmount).HasPrecision(18, 2);
        b.Property(x => x.VatRate).HasPrecision(5, 2);
        b.Property(x => x.TaxableAmount).HasPrecision(18, 2);
        b.Property(x => x.VatAmount).HasPrecision(18, 2);
        b.Property(x => x.LineTotal).HasPrecision(18, 2);
        b.HasIndex(x => new { x.OrgId, x.BillId, x.LineNumber }).IsUnique();
    }
}

internal sealed class PurchaseBillPaymentConfiguration : IEntityTypeConfiguration<PurchaseBillPayment>
{
    public void Configure(EntityTypeBuilder<PurchaseBillPayment> b)
    {
        b.ToTable("purchase_bill_payments", "purchase");
        b.HasKey(x => x.Id);
        b.Property(x => x.Method).IsRequired().HasMaxLength(30);
        b.Property(x => x.Amount).HasPrecision(18, 2);
        b.Property(x => x.Reference).HasMaxLength(100);
        b.HasIndex(x => new { x.OrgId, x.BillId, x.Sequence }).IsUnique();
    }
}

public static class PurchaseModelConfiguration
{
    public static void Apply(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfiguration(new SupplierConfiguration());
        modelBuilder.ApplyConfiguration(new PurchaseBillConfiguration());
        modelBuilder.ApplyConfiguration(new PurchaseBillLineConfiguration());
        modelBuilder.ApplyConfiguration(new PurchaseBillPaymentConfiguration());
    }
}
