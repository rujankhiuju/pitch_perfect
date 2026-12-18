using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ims.Modules.Inventory;

internal sealed class WarehouseConfiguration : IEntityTypeConfiguration<Warehouse>
{
    public void Configure(EntityTypeBuilder<Warehouse> b)
    {
        b.ToTable("warehouses", "inventory");
        b.HasKey(x => x.Id);
        b.Property(x => x.Name).IsRequired().HasMaxLength(200);
        b.Property(x => x.AllowNegative).HasDefaultValue(false);
        b.HasIndex(x => new { x.OrgId, x.BranchId, x.Name });
        b.HasIndex(x => new { x.OrgId, x.UpdatedAt });
    }
}

internal sealed class StockBalanceConfiguration : IEntityTypeConfiguration<StockBalance>
{
    public void Configure(EntityTypeBuilder<StockBalance> b)
    {
        b.ToTable("stock_balances", "inventory");
        b.HasKey(x => x.Id);
        b.HasIndex(x => new { x.OrgId, x.WarehouseId, x.ProductId }).IsUnique();
        b.Property(x => x.Quantity).HasPrecision(18, 4);
    }
}

internal sealed class StockLedgerConfiguration : IEntityTypeConfiguration<StockLedger>
{
    public void Configure(EntityTypeBuilder<StockLedger> b)
    {
        b.ToTable("stock_ledger", "inventory");
        b.HasKey(x => x.Id);
        b.Property(x => x.QuantityChange).HasPrecision(18, 4);
        b.Property(x => x.BalanceAfter).HasPrecision(18, 4);
        b.Property(x => x.UnitCost).HasPrecision(18, 4);
        b.Property(x => x.ReferenceType).IsRequired().HasMaxLength(40);
        b.Property(x => x.ReferenceNumber).HasMaxLength(100);
        b.Property(x => x.Notes).HasMaxLength(500);
        b.HasIndex(x => new { x.OrgId, x.ProductId, x.OccurredAtUtc });
        b.HasIndex(x => new { x.OrgId, x.ReferenceType, x.ReferenceId });
    }
}

internal sealed class StockAdjustmentConfiguration : IEntityTypeConfiguration<StockAdjustment>
{
    public void Configure(EntityTypeBuilder<StockAdjustment> b)
    {
        b.ToTable("stock_adjustments", "inventory");
        b.HasKey(x => x.Id);
        b.Property(x => x.Reason).IsRequired().HasMaxLength(200);
        b.Property(x => x.Notes).HasMaxLength(500);
        b.HasIndex(x => new { x.OrgId, x.AdjustedAtUtc });
    }
}

internal sealed class StockAdjustmentLineConfiguration : IEntityTypeConfiguration<StockAdjustmentLine>
{
    public void Configure(EntityTypeBuilder<StockAdjustmentLine> b)
    {
        b.ToTable("stock_adjustment_lines", "inventory");
        b.HasKey(x => x.Id);
        b.Property(x => x.QuantityChange).HasPrecision(18, 4);
        b.Property(x => x.UnitCost).HasPrecision(18, 4);
        b.HasIndex(x => new { x.OrgId, x.AdjustmentId });
    }
}

public static class InventoryModelConfiguration
{
    public static void Apply(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfiguration(new WarehouseConfiguration());
        modelBuilder.ApplyConfiguration(new StockBalanceConfiguration());
        modelBuilder.ApplyConfiguration(new StockLedgerConfiguration());
        modelBuilder.ApplyConfiguration(new StockAdjustmentConfiguration());
        modelBuilder.ApplyConfiguration(new StockAdjustmentLineConfiguration());
    }
}
