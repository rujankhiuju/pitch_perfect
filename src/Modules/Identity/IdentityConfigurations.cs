using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ims.Modules.Identity;

internal sealed class OrganizationConfiguration : IEntityTypeConfiguration<Organization>
{
    public void Configure(EntityTypeBuilder<Organization> b)
    {
        b.ToTable("organizations", "identity");
        b.HasKey(x => x.Id);
        b.Property(x => x.Slug).IsRequired().HasMaxLength(50);
        b.HasIndex(x => x.Slug).IsUnique();
        b.Property(x => x.DisplayName).HasMaxLength(200);
        b.Property(x => x.LegalName).HasMaxLength(200);
        b.Property(x => x.Pan).HasMaxLength(30);
        b.Property(x => x.VatNumber).HasMaxLength(30);
        b.Property(x => x.Address).HasMaxLength(500);
        b.Property(x => x.Phone).HasMaxLength(40);
        b.Property(x => x.Email).HasMaxLength(200);
        b.Property(x => x.InvoiceHeaderNote).HasMaxLength(500);
        b.Property(x => x.LogoUrl).HasMaxLength(1000);
        b.Property(x => x.SetupComplete).HasDefaultValue(false);
    }
}

internal sealed class StoreSettingsConfiguration : IEntityTypeConfiguration<StoreSettings>
{
    public void Configure(EntityTypeBuilder<StoreSettings> b)
    {
        b.ToTable("store_settings", "identity");
        b.HasKey(x => x.OrgId);
        b.Property(x => x.OrgId).ValueGeneratedNever();
        b.HasOne<Organization>()
            .WithMany()
            .HasForeignKey(x => x.OrgId)
            .OnDelete(DeleteBehavior.Cascade);
        b.Property(x => x.BusinessType).IsRequired().HasMaxLength(30);
        b.Property(x => x.DefaultVatRate).HasPrecision(5, 2);
        b.Property(x => x.PaymentMethods).IsRequired().HasColumnType("jsonb").HasDefaultValueSql("'[]'::jsonb");
        b.Property(x => x.ReceiptWidthMm).HasDefaultValue(80);
        b.Property(x => x.DefaultInvoiceSeries).IsRequired().HasMaxLength(10);
        b.Property(x => x.AllowNegativeStock).HasDefaultValue(false);
    }
}

internal sealed class BranchConfiguration : IEntityTypeConfiguration<Branch>
{
    public void Configure(EntityTypeBuilder<Branch> b)
    {
        b.ToTable("branches", "identity");
        b.HasKey(x => x.Id);
        b.HasOne<Organization>()
            .WithMany()
            .HasForeignKey(x => x.OrgId)
            .OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => new { x.OrgId, x.Code }).IsUnique();
        b.Property(x => x.Name).IsRequired().HasMaxLength(200);
        b.Property(x => x.Code).IsRequired().HasMaxLength(20);
        b.Property(x => x.Address).HasMaxLength(500);
        b.Property(x => x.Phone).HasMaxLength(40);
    }
}

internal sealed class RoleConfiguration : IEntityTypeConfiguration<Role>
{
    public void Configure(EntityTypeBuilder<Role> b)
    {
        b.ToTable("roles", "identity");
        b.HasKey(x => x.Id);
        b.HasOne<Organization>()
            .WithMany()
            .HasForeignKey(x => x.OrgId)
            .OnDelete(DeleteBehavior.Cascade);
        b.Property(x => x.Name).IsRequired().HasMaxLength(30);
        b.HasIndex(x => new { x.OrgId, x.Name }).IsUnique();
        b.Property(x => x.Permissions).IsRequired().HasColumnType("jsonb").HasDefaultValueSql("'[]'::jsonb");
    }
}

internal sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> b)
    {
        b.ToTable("users", "identity");
        b.HasKey(x => x.Id);
        b.HasOne<Organization>()
            .WithMany()
            .HasForeignKey(x => x.OrgId)
            .OnDelete(DeleteBehavior.Cascade);
        b.HasOne<Branch>()
            .WithMany()
            .HasForeignKey(x => x.BranchId)
            .OnDelete(DeleteBehavior.SetNull);
        b.HasOne(x => x.Role)
            .WithMany()
            .HasForeignKey(x => x.RoleId)
            .OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.OrgId, x.Email }).IsUnique();
        b.Property(x => x.Email).IsRequired().HasMaxLength(200);
        b.Property(x => x.FullName).IsRequired().HasMaxLength(200);
        b.Property(x => x.PasswordHash).IsRequired().HasMaxLength(500);
        b.Property(x => x.PinHash).HasMaxLength(500);
        b.Property(x => x.IsActive).HasColumnName("active");
    }
}

internal sealed class DeviceConfiguration : IEntityTypeConfiguration<Device>
{
    public void Configure(EntityTypeBuilder<Device> b)
    {
        b.ToTable("devices", "identity");
        b.HasKey(x => x.Id);
        b.HasOne<Organization>()
            .WithMany()
            .HasForeignKey(x => x.OrgId)
            .OnDelete(DeleteBehavior.Cascade);
        b.HasOne<Branch>()
            .WithMany()
            .HasForeignKey(x => x.BranchId)
            .OnDelete(DeleteBehavior.Cascade);
        b.Property(x => x.Name).IsRequired().HasMaxLength(200);
        b.Property(x => x.TokenHash).IsRequired().HasMaxLength(128);
        b.HasIndex(x => new { x.OrgId, x.TokenHash }).IsUnique();
        b.HasIndex(x => new { x.OrgId, x.BranchId });
    }
}

internal sealed class RefreshTokenConfiguration : IEntityTypeConfiguration<RefreshToken>
{
    public void Configure(EntityTypeBuilder<RefreshToken> b)
    {
        b.ToTable("refresh_tokens", "identity");
        b.HasKey(x => x.Id);
        b.HasOne<Organization>()
            .WithMany()
            .HasForeignKey(x => x.OrgId)
            .OnDelete(DeleteBehavior.Cascade);
        b.HasOne<User>()
            .WithMany()
            .HasForeignKey(x => x.UserId)
            .OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => x.TokenHash).IsUnique();
        b.HasIndex(x => new { x.OrgId, x.FamilyId });
        b.Property(x => x.TokenHash).IsRequired().HasMaxLength(128);
        b.Property(x => x.CreatedByIp).HasMaxLength(64);
    }
}

public static class IdentityModelConfiguration
{
    public static void Apply(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfiguration(new OrganizationConfiguration());
        modelBuilder.ApplyConfiguration(new StoreSettingsConfiguration());
        modelBuilder.ApplyConfiguration(new BranchConfiguration());
        modelBuilder.ApplyConfiguration(new RoleConfiguration());
        modelBuilder.ApplyConfiguration(new UserConfiguration());
        modelBuilder.ApplyConfiguration(new DeviceConfiguration());
        modelBuilder.ApplyConfiguration(new RefreshTokenConfiguration());
    }
}
