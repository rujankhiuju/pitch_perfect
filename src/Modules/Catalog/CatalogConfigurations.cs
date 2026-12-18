using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ims.Modules.Catalog;

internal sealed class CategoryConfiguration : IEntityTypeConfiguration<Category>
{
    public void Configure(EntityTypeBuilder<Category> b)
    {
        b.ToTable("categories", "catalog");
        b.HasKey(x => x.Id);
        b.Property(x => x.Name).IsRequired().HasMaxLength(120);
        b.HasIndex(x => new { x.OrgId, x.Name }).IsUnique();
        b.HasIndex(x => new { x.OrgId, x.UpdatedAt });
    }
}

internal sealed class ProductConfiguration : IEntityTypeConfiguration<Product>
{
    public void Configure(EntityTypeBuilder<Product> b)
    {
        b.ToTable("products", "catalog");
        b.HasKey(x => x.Id);
        b.Property(x => x.Sku).IsRequired().HasMaxLength(50);
        b.Property(x => x.Name).IsRequired().HasMaxLength(200);
        b.Property(x => x.Barcode).HasMaxLength(64);
        b.Property(x => x.UnitName).IsRequired().HasMaxLength(30);
        b.Property(x => x.SalePrice).HasPrecision(18, 2);
        b.Property(x => x.PurchasePrice).HasPrecision(18, 4);
        b.Property(x => x.VatRate).HasPrecision(5, 2);
        b.HasIndex(x => new { x.OrgId, x.Sku }).IsUnique();
        b.HasIndex(x => new { x.OrgId, x.Barcode });
        b.HasIndex(x => new { x.OrgId, x.UpdatedAt });
    }
}

public static class CatalogModelConfiguration
{
    public static void Apply(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfiguration(new CategoryConfiguration());
        modelBuilder.ApplyConfiguration(new ProductConfiguration());
    }
}
