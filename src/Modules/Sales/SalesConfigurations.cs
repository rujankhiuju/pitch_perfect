using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ims.Modules.Sales;

internal sealed class DocSeriesConfiguration : IEntityTypeConfiguration<DocSeries>
{
    public void Configure(EntityTypeBuilder<DocSeries> b)
    {
        b.ToTable("doc_series", "sales");
        b.HasKey(x => x.Id);
        b.HasIndex(x => new { x.OrgId, x.BranchId, x.Series, x.FiscalYear }).IsUnique();
        b.Property(x => x.Series).IsRequired().HasMaxLength(10);
        b.Property(x => x.FiscalYear).IsRequired().HasMaxLength(10);
    }
}

internal sealed class OfflineNumberBlockConfiguration : IEntityTypeConfiguration<OfflineNumberBlock>
{
    public void Configure(EntityTypeBuilder<OfflineNumberBlock> b)
    {
        b.ToTable("offline_number_blocks", "sales");
        b.HasKey(x => x.Id);
        b.Property(x => x.Series).IsRequired().HasMaxLength(10);
        b.Property(x => x.FiscalYear).IsRequired().HasMaxLength(10);
        b.Property(x => x.Status).IsRequired().HasMaxLength(20);
        b.HasIndex(x => new { x.OrgId, x.Status, x.ExpiresAtUtc });
        b.HasIndex(x => new { x.OrgId, x.BranchId, x.Series, x.FiscalYear, x.StartSequence, x.EndSequence });
    }
}

internal sealed class OfflineNumberCancellationConfiguration : IEntityTypeConfiguration<OfflineNumberCancellation>
{
    public void Configure(EntityTypeBuilder<OfflineNumberCancellation> b)
    {
        b.ToTable("offline_number_cancellations", "sales");
        b.HasKey(x => x.Id);
        b.Property(x => x.Series).IsRequired().HasMaxLength(10);
        b.Property(x => x.FiscalYear).IsRequired().HasMaxLength(10);
        b.Property(x => x.Number).IsRequired().HasMaxLength(40);
        b.Property(x => x.Reason).IsRequired().HasMaxLength(40);
        b.HasIndex(x => new { x.OrgId, x.BranchId, x.Series, x.FiscalYear, x.Sequence }).IsUnique();
    }
}

internal sealed class InvoiceChainHeadConfiguration : IEntityTypeConfiguration<InvoiceChainHead>
{
    public void Configure(EntityTypeBuilder<InvoiceChainHead> b)
    {
        b.ToTable("invoice_chain_heads", "sales");
        b.HasKey(x => new { x.OrgId, x.BranchId, x.Series, x.FiscalYear });
        b.Property(x => x.Series).IsRequired().HasMaxLength(10);
        b.Property(x => x.FiscalYear).IsRequired().HasMaxLength(10);
        b.Property(x => x.LastHash).IsRequired().HasMaxLength(64);
    }
}

internal sealed class CustomerConfiguration : IEntityTypeConfiguration<Customer>
{
    public void Configure(EntityTypeBuilder<Customer> b)
    {
        b.ToTable("customers", "sales");
        b.HasKey(x => x.Id);
        b.Property(x => x.Name).IsRequired().HasMaxLength(200);
        b.Property(x => x.Phone).HasMaxLength(40);
        b.Property(x => x.CreditLimit).HasPrecision(18, 2);
        b.HasIndex(x => new { x.OrgId, x.Name });
    }
}

internal sealed class InvoiceConfiguration : IEntityTypeConfiguration<Invoice>
{
    public void Configure(EntityTypeBuilder<Invoice> b)
    {
        b.ToTable("invoices", "sales");
        b.HasKey(x => x.Id);
        b.Property(x => x.Series).IsRequired().HasMaxLength(10);
        b.Property(x => x.FiscalYear).IsRequired().HasMaxLength(10);
        b.Property(x => x.DocumentNumber).IsRequired().HasMaxLength(40);
        b.Property(x => x.Status).IsRequired().HasMaxLength(20);
        b.Property(x => x.Source).IsRequired().HasMaxLength(20);
        b.Property(x => x.BsDate).IsRequired().HasMaxLength(10);
        b.Property(x => x.TaxableAmount).HasPrecision(18, 2);
        b.Property(x => x.VatAmount).HasPrecision(18, 2);
        b.Property(x => x.TotalAmount).HasPrecision(18, 2);
        b.Property(x => x.PaidAmount).HasPrecision(18, 2);
        b.Property(x => x.ChangeDue).HasPrecision(18, 2);
        b.Property(x => x.ReviewReasons).HasColumnType("text[]");
        b.Property(x => x.PrevHash).IsRequired().HasMaxLength(64);
        b.Property(x => x.InvoiceHash).IsRequired().HasMaxLength(64);
        b.Property(x => x.StoreSnapshotJson).IsRequired().HasColumnType("jsonb");
        b.Property(x => x.Notes).HasMaxLength(500);
        b.HasIndex(x => new { x.OrgId, x.BranchId, x.Series, x.FiscalYear, x.DocumentNumber }).IsUnique();
        b.HasIndex(x => new { x.OrgId, x.BranchId, x.Series, x.FiscalYear, x.Sequence }).IsUnique();
        b.HasIndex(x => new { x.OrgId, x.BranchId, x.Series, x.FiscalYear, x.ChainSequence }).IsUnique();
        b.HasIndex(x => new { x.OrgId, x.OccurredAtUtc });
        b.HasIndex(x => new { x.OrgId, x.CustomerId });
    }
}

internal sealed class InvoiceLineConfiguration : IEntityTypeConfiguration<InvoiceLine>
{
    public void Configure(EntityTypeBuilder<InvoiceLine> b)
    {
        b.ToTable("invoice_lines", "sales");
        b.HasKey(x => x.Id);
        b.Property(x => x.Sku).HasMaxLength(50);
        b.Property(x => x.Description).IsRequired().HasMaxLength(200);
        b.Property(x => x.UnitName).HasMaxLength(30);
        b.Property(x => x.Quantity).HasPrecision(18, 4);
        b.Property(x => x.UnitPrice).HasPrecision(18, 2);
        b.Property(x => x.DiscountAmount).HasPrecision(18, 2);
        b.Property(x => x.VatRate).HasPrecision(5, 2);
        b.Property(x => x.GrossAmount).HasPrecision(18, 2);
        b.Property(x => x.TaxableAmount).HasPrecision(18, 2);
        b.Property(x => x.VatAmount).HasPrecision(18, 2);
        b.Property(x => x.LineTotal).HasPrecision(18, 2);
        b.HasIndex(x => new { x.OrgId, x.InvoiceId, x.LineNumber }).IsUnique();
    }
}

internal sealed class PaymentConfiguration : IEntityTypeConfiguration<Payment>
{
    public void Configure(EntityTypeBuilder<Payment> b)
    {
        b.ToTable("payments", "sales");
        b.HasKey(x => x.Id);
        b.Property(x => x.Method).IsRequired().HasMaxLength(30);
        b.Property(x => x.Amount).HasPrecision(18, 2);
        b.Property(x => x.Reference).HasMaxLength(100);
        b.HasIndex(x => new { x.OrgId, x.InvoiceId, x.Sequence }).IsUnique();
    }
}

internal sealed class CreditNoteConfiguration : IEntityTypeConfiguration<CreditNote>
{
    public void Configure(EntityTypeBuilder<CreditNote> b)
    {
        b.ToTable("credit_notes", "sales");
        b.HasKey(x => x.Id);
        b.Property(x => x.Series).IsRequired().HasMaxLength(10);
        b.Property(x => x.FiscalYear).IsRequired().HasMaxLength(10);
        b.Property(x => x.DocumentNumber).IsRequired().HasMaxLength(40);
        b.Property(x => x.Status).IsRequired().HasMaxLength(20);
        b.Property(x => x.Reason).IsRequired().HasMaxLength(300);
        b.Property(x => x.Source).HasMaxLength(20);
        b.Property(x => x.BsDate).IsRequired().HasMaxLength(10);
        b.Property(x => x.TaxableAmount).HasPrecision(18, 2);
        b.Property(x => x.VatAmount).HasPrecision(18, 2);
        b.Property(x => x.TotalAmount).HasPrecision(18, 2);
        b.Property(x => x.ReviewReasons).HasColumnType("text[]");
        b.Property(x => x.StoreSnapshotJson).IsRequired().HasColumnType("jsonb");
        b.HasIndex(x => new { x.OrgId, x.BranchId, x.Series, x.FiscalYear, x.DocumentNumber }).IsUnique();
        b.HasIndex(x => new { x.OrgId, x.InvoiceId });
    }
}

internal sealed class CreditNoteLineConfiguration : IEntityTypeConfiguration<CreditNoteLine>
{
    public void Configure(EntityTypeBuilder<CreditNoteLine> b)
    {
        b.ToTable("credit_note_lines", "sales");
        b.HasKey(x => x.Id);
        b.Property(x => x.Description).IsRequired().HasMaxLength(200);
        b.Property(x => x.Quantity).HasPrecision(18, 4);
        b.Property(x => x.UnitPrice).HasPrecision(18, 2);
        b.Property(x => x.DiscountAmount).HasPrecision(18, 2);
        b.Property(x => x.VatRate).HasPrecision(5, 2);
        b.Property(x => x.TaxableAmount).HasPrecision(18, 2);
        b.Property(x => x.VatAmount).HasPrecision(18, 2);
        b.Property(x => x.LineTotal).HasPrecision(18, 2);
        b.HasIndex(x => new { x.OrgId, x.CreditNoteId });
        b.HasIndex(x => new { x.OrgId, x.OriginalInvoiceLineId });
    }
}

public static class SalesModelConfiguration
{
    public static void Apply(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfiguration(new DocSeriesConfiguration());
        modelBuilder.ApplyConfiguration(new OfflineNumberBlockConfiguration());
        modelBuilder.ApplyConfiguration(new OfflineNumberCancellationConfiguration());
        modelBuilder.ApplyConfiguration(new InvoiceChainHeadConfiguration());
        modelBuilder.ApplyConfiguration(new CustomerConfiguration());
        modelBuilder.ApplyConfiguration(new InvoiceConfiguration());
        modelBuilder.ApplyConfiguration(new InvoiceLineConfiguration());
        modelBuilder.ApplyConfiguration(new PaymentConfiguration());
        modelBuilder.ApplyConfiguration(new CreditNoteConfiguration());
        modelBuilder.ApplyConfiguration(new CreditNoteLineConfiguration());
    }
}
