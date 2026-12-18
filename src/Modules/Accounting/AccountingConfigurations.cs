using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ims.Modules.Accounting;

internal sealed class AccountConfiguration : IEntityTypeConfiguration<Account>
{
    public void Configure(EntityTypeBuilder<Account> b)
    {
        b.ToTable("accounts", "accounting");
        b.HasKey(x => x.Id);
        b.Property(x => x.Code).IsRequired().HasMaxLength(20);
        b.Property(x => x.Name).IsRequired().HasMaxLength(120);
        b.Property(x => x.Type).IsRequired().HasMaxLength(20);
        b.HasIndex(x => new { x.OrgId, x.Code }).IsUnique();
    }
}

internal sealed class JournalEntryConfiguration : IEntityTypeConfiguration<JournalEntry>
{
    public void Configure(EntityTypeBuilder<JournalEntry> b)
    {
        b.ToTable("journal_entries", "accounting");
        b.HasKey(x => x.Id);
        b.Property(x => x.Series).IsRequired().HasMaxLength(10);
        b.Property(x => x.FiscalYear).IsRequired().HasMaxLength(10);
        b.Property(x => x.DocumentNumber).IsRequired().HasMaxLength(40);
        b.Property(x => x.BsDate).IsRequired().HasMaxLength(10);
        b.Property(x => x.SourceType).IsRequired().HasMaxLength(40);
        b.Property(x => x.Narration).IsRequired().HasMaxLength(500);
        b.Property(x => x.Status).IsRequired().HasMaxLength(20);
        b.Property(x => x.TotalDebit).HasPrecision(18, 2);
        b.Property(x => x.TotalCredit).HasPrecision(18, 2);
        b.HasIndex(x => new { x.OrgId, x.BranchId, x.Series, x.FiscalYear, x.DocumentNumber }).IsUnique();
        b.HasIndex(x => new { x.OrgId, x.OccurredAtUtc });
        b.HasIndex(x => new { x.OrgId, x.SourceType, x.SourceId });
    }
}

internal sealed class JournalLineConfiguration : IEntityTypeConfiguration<JournalLine>
{
    public void Configure(EntityTypeBuilder<JournalLine> b)
    {
        b.ToTable("journal_lines", "accounting");
        b.HasKey(x => x.Id);
        b.Property(x => x.Debit).HasPrecision(18, 2);
        b.Property(x => x.Credit).HasPrecision(18, 2);
        b.Property(x => x.Memo).HasMaxLength(300);
        b.HasIndex(x => new { x.OrgId, x.JournalEntryId });
        b.HasIndex(x => new { x.OrgId, x.AccountId });
    }
}

public static class AccountingModelConfiguration
{
    public static void Apply(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfiguration(new AccountConfiguration());
        modelBuilder.ApplyConfiguration(new JournalEntryConfiguration());
        modelBuilder.ApplyConfiguration(new JournalLineConfiguration());
    }
}
