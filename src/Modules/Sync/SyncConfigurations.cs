using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ims.Modules.Sync;

internal sealed class SyncFailedItemConfiguration : IEntityTypeConfiguration<SyncFailedItem>
{
    public void Configure(EntityTypeBuilder<SyncFailedItem> b)
    {
        b.ToTable("failed_items", "sync");
        b.HasKey(x => x.Id);
        b.Property(x => x.IdempotencyKey).IsRequired().HasMaxLength(100);
        b.Property(x => x.PayloadJson).IsRequired().HasColumnType("jsonb");
        b.Property(x => x.ErrorCode).IsRequired().HasMaxLength(60);
        b.Property(x => x.ErrorMessage).IsRequired().HasMaxLength(1000);
        b.Property(x => x.ErrorDetailsJson).HasColumnType("jsonb");
        b.Property(x => x.Status).IsRequired().HasMaxLength(20);
        b.HasIndex(x => new { x.OrgId, x.IdempotencyKey, x.Status });
        b.HasIndex(x => new { x.OrgId, x.Status, x.UpdatedAt });
    }
}

internal sealed class CbmsCredentialConfiguration : IEntityTypeConfiguration<CbmsCredential>
{
    public void Configure(EntityTypeBuilder<CbmsCredential> b)
    {
        b.ToTable("cbms_credentials", "sync");
        b.HasKey(x => x.Id);
        b.HasIndex(x => x.OrgId).IsUnique();
        b.Property(x => x.EndpointUrl).IsRequired().HasMaxLength(500);
        b.Property(x => x.Username).IsRequired().HasMaxLength(200);
        b.Property(x => x.PasswordEncrypted).IsRequired().HasMaxLength(2000);
    }
}

public static class SyncModelConfiguration
{
    public static void Apply(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfiguration(new SyncFailedItemConfiguration());
        modelBuilder.ApplyConfiguration(new CbmsCredentialConfiguration());
    }
}
