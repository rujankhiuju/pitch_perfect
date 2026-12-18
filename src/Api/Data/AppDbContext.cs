using System.Text;
using Ims.Api.Infrastructure;
using Ims.Modules.Accounting;
using Ims.Modules.Catalog;
using Ims.Modules.Identity;
using Ims.Modules.Inventory;
using Ims.Modules.Purchase;
using Ims.Modules.Reporting;
using Ims.Modules.Sales;
using Ims.Modules.Sync;
using Ims.Shared.Audit;
using Ims.Shared.Events;
using Ims.Shared.Idempotency;
using Ims.Shared.Outbox;
using Ims.Shared.Primitives;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ims.Api.Data;

public sealed class AppDbContext : DbContext
{
    private readonly IDomainEventDispatcher _dispatcher;
    private readonly IAuditContext _auditContext;

    public AppDbContext(DbContextOptions<AppDbContext> options, IDomainEventDispatcher dispatcher, IAuditContext auditContext)
        : base(options)
    {
        _dispatcher = dispatcher;
        _auditContext = auditContext;
    }

    public DbSet<Organization> Organizations => Set<Organization>();
    public DbSet<StoreSettings> StoreSettings => Set<StoreSettings>();
    public DbSet<Branch> Branches => Set<Branch>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<User> Users => Set<User>();
    public DbSet<Device> Devices => Set<Device>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<Warehouse> Warehouses => Set<Warehouse>();
    public DbSet<StockBalance> StockBalances => Set<StockBalance>();
    public DbSet<StockLedger> StockLedger => Set<StockLedger>();
    public DbSet<StockAdjustment> StockAdjustments => Set<StockAdjustment>();
    public DbSet<StockAdjustmentLine> StockAdjustmentLines => Set<StockAdjustmentLine>();
    public DbSet<DocSeries> DocSeries => Set<DocSeries>();
    public DbSet<OfflineNumberBlock> OfflineNumberBlocks => Set<OfflineNumberBlock>();
    public DbSet<OfflineNumberCancellation> OfflineNumberCancellations => Set<OfflineNumberCancellation>();
    public DbSet<InvoiceChainHead> InvoiceChainHeads => Set<InvoiceChainHead>();
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<Invoice> Invoices => Set<Invoice>();
    public DbSet<InvoiceLine> InvoiceLines => Set<InvoiceLine>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<CreditNote> CreditNotes => Set<CreditNote>();
    public DbSet<CreditNoteLine> CreditNoteLines => Set<CreditNoteLine>();
    public DbSet<Supplier> Suppliers => Set<Supplier>();
    public DbSet<PurchaseBill> PurchaseBills => Set<PurchaseBill>();
    public DbSet<PurchaseBillLine> PurchaseBillLines => Set<PurchaseBillLine>();
    public DbSet<PurchaseBillPayment> PurchaseBillPayments => Set<PurchaseBillPayment>();
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<JournalEntry> JournalEntries => Set<JournalEntry>();
    public DbSet<JournalLine> JournalLines => Set<JournalLine>();
    public DbSet<SyncFailedItem> SyncFailedItems => Set<SyncFailedItem>();
    public DbSet<CbmsCredential> CbmsCredentials => Set<CbmsCredential>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<IdempotencyKey> IdempotencyKeys => Set<IdempotencyKey>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        IdentityModelConfiguration.Apply(modelBuilder);
        CatalogModelConfiguration.Apply(modelBuilder);
        InventoryModelConfiguration.Apply(modelBuilder);
        SalesModelConfiguration.Apply(modelBuilder);
        PurchaseModelConfiguration.Apply(modelBuilder);
        AccountingModelConfiguration.Apply(modelBuilder);
        SyncModelConfiguration.Apply(modelBuilder);
        ReportingModelConfiguration.Apply(modelBuilder);

        modelBuilder.Entity<AuditLog>(ConfigureAuditLog);
        modelBuilder.Entity<OutboxMessage>(ConfigureOutbox);
        modelBuilder.Entity<IdempotencyKey>(ConfigureIdempotency);

        ApplySnakeCaseColumns(modelBuilder);
        base.OnModelCreating(modelBuilder);
    }

    private static void ConfigureAuditLog(EntityTypeBuilder<AuditLog> b)
    {
        b.ToTable("audit_log", "shared");
        b.HasKey(x => x.Id);
        b.Property(x => x.Actor).IsRequired().HasMaxLength(200);
        b.Property(x => x.EntityType).IsRequired().HasMaxLength(200);
        b.Property(x => x.EntityId).IsRequired().HasMaxLength(100);
        b.Property(x => x.Action).IsRequired().HasMaxLength(100);
        b.Property(x => x.IpAddress).HasMaxLength(64);
        b.Property(x => x.BeforeJson).HasColumnType("jsonb");
        b.Property(x => x.AfterJson).HasColumnType("jsonb");
        b.HasIndex(x => new { x.OrgId, x.OccurredAtUtc });
        b.HasIndex(x => new { x.OrgId, x.EntityType, x.EntityId });
    }

    private static void ConfigureOutbox(EntityTypeBuilder<OutboxMessage> b)
    {
        b.ToTable("outbox_messages", "shared");
        b.HasKey(x => x.Id);
        b.Property(x => x.MessageType).IsRequired().HasMaxLength(100);
        b.Property(x => x.PayloadJson).IsRequired().HasColumnType("jsonb");
        b.Property(x => x.RequestRedactedJson).IsRequired().HasColumnType("jsonb");
        b.Property(x => x.ResponseRedactedJson).HasColumnType("jsonb");
        b.Property(x => x.Status).IsRequired().HasMaxLength(20);
        b.Property(x => x.LockedBy).HasMaxLength(100);
        b.Property(x => x.LastError).HasMaxLength(1000);
        b.HasIndex(x => new { x.OrgId, x.Status, x.NextAttemptAt });
        b.HasIndex(x => new { x.Status, x.NextAttemptAt });
    }

    private static void ConfigureIdempotency(EntityTypeBuilder<IdempotencyKey> b)
    {
        b.ToTable("idempotency_keys", "shared");
        b.HasKey(x => x.Id);
        b.Property(x => x.Scope).IsRequired().HasMaxLength(100);
        b.Property(x => x.Key).IsRequired().HasMaxLength(100);
        b.Property(x => x.RequestHash).IsRequired().HasMaxLength(64);
        b.Property(x => x.ResponseRef).IsRequired().HasMaxLength(200);
        b.HasIndex(x => new { x.OrgId, x.Scope, x.Key }).IsUnique();
    }

    private static void ApplySnakeCaseColumns(ModelBuilder modelBuilder)
    {
        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            if (entityType.ClrType is null || entityType.IsOwned()) continue;
            var builder = modelBuilder.Entity(entityType.ClrType);
            foreach (var property in entityType.GetProperties())
            {
                if (property.IsShadowProperty()) continue;
                // Preserve explicit column names (e.g. users.active vs. the IsActive property name).
                if (property.FindAnnotation(RelationalAnnotationNames.ColumnName) is not null) continue;
                builder.Property(property.Name).HasColumnName(ToSnakeCase(property.Name));
            }
        }
    }

    public static string ToSnakeCase(string name)
    {
        if (string.IsNullOrEmpty(name)) return name;
        var sb = new StringBuilder(name.Length + 8);
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (char.IsUpper(c))
            {
                if (i > 0)
                {
                    var prev = name[i - 1];
                    var nextIsLower = i + 1 < name.Length && char.IsLower(name[i + 1]);
                    if (!char.IsUpper(prev) || nextIsLower) sb.Append('_');
                }
                sb.Append(char.ToLowerInvariant(c));
            }
            else
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        var result = 0;
        while (true)
        {
            var sources = ChangeTracker.Entries()
                .Select(e => e.Entity as IHasDomainEvents)
                .Where(e => e is not null && e.DomainEvents.Count > 0)
                .Select(e => e!)
                .Distinct()
                .ToList();
            var events = sources.SelectMany(s => s.DomainEvents).ToList();

            AddAuditEntries();
            if (!ChangeTracker.HasChanges() && events.Count == 0) break;

            result += await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
            if (events.Count == 0) break;

            foreach (var source in sources) source.ClearDomainEvents();
            await _dispatcher.DispatchAsync(events, cancellationToken);
        }
        return result;
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        var result = 0;
        while (true)
        {
            var sources = ChangeTracker.Entries()
                .Select(e => e.Entity as IHasDomainEvents)
                .Where(e => e is not null && e.DomainEvents.Count > 0)
                .Select(e => e!)
                .Distinct()
                .ToList();
            var events = sources.SelectMany(s => s.DomainEvents).ToList();

            AddAuditEntries();
            if (!ChangeTracker.HasChanges() && events.Count == 0) break;

            result += base.SaveChanges(acceptAllChangesOnSuccess);
            if (events.Count == 0) break;

            foreach (var source in sources) source.ClearDomainEvents();
            _dispatcher.DispatchAsync(events).GetAwaiter().GetResult();
        }
        return result;
    }

    private void AddAuditEntries()
    {
        ChangeTracker.DetectChanges();
        var auditRows = new List<AuditLog>();
        var now = DateTimeOffset.UtcNow;
        foreach (var entry in ChangeTracker.Entries().ToList())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted)) continue;
            var entity = entry.Entity;
            if (entity is AuditLog or OutboxMessage or IdempotencyKey) continue;
            if (entity is DailySalesView or OutstandingCreditView or NegativeStockView) continue;

            var orgId = ResolveOrgId(entity);
            if (orgId is null || orgId == Guid.Empty) continue;
            var branchId = ResolveBranchId(entity) ?? _auditContext.BranchId;
            var idProperty = entry.Properties.FirstOrDefault(p => p.Metadata.Name == "Id");
            var entityId = idProperty is null ? string.Empty : Convert.ToString(idProperty.CurrentValue) ?? string.Empty;
            if (string.IsNullOrEmpty(entityId) && idProperty is not null)
                entityId = Convert.ToString(idProperty.OriginalValue) ?? string.Empty;

            var action = entry.State switch
            {
                EntityState.Added => "create",
                EntityState.Modified => "update",
                EntityState.Deleted => "delete",
                _ => "change"
            };
            var before = entry.State == EntityState.Added ? null : SerializeEntry(entry, original: true);
            var after = entry.State == EntityState.Deleted ? null : SerializeEntry(entry, original: false);
            auditRows.Add(new AuditLog
            {
                OrgId = orgId.Value,
                BranchId = branchId,
                UserId = _auditContext.UserId,
                Actor = string.IsNullOrWhiteSpace(_auditContext.Actor) ? "system" : _auditContext.Actor,
                DeviceId = _auditContext.DeviceId,
                IpAddress = _auditContext.IpAddress,
                EntityType = entity.GetType().Name,
                EntityId = entityId,
                Action = action,
                BeforeJson = before,
                AfterJson = after,
                OccurredAtUtc = now
            });
        }
        if (auditRows.Count > 0) Set<AuditLog>().AddRange(auditRows);
    }

    private static string? SerializeEntry(Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry entry, bool original)
    {
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var prop in entry.Properties)
        {
            if (prop.Metadata.IsShadowProperty()) continue;
            var value = original ? prop.OriginalValue : prop.CurrentValue;
            values[prop.Metadata.Name] = value;
        }
        return AuditSerialization.SerializeValues(values);
    }

    private static Guid? ResolveOrgId(object entity)
    {
        if (entity is Organization org) return org.Id;
        if (entity is IHasOrgId hasOrg) return hasOrg.OrgId;
        var property = entity.GetType().GetProperty("OrgId");
        return property?.GetValue(entity) is Guid guid ? guid : null;
    }

    private static Guid? ResolveBranchId(object entity)
    {
        if (entity is IHasBranchId hasBranch) return hasBranch.BranchId;
        if (entity is Branch branch) return branch.Id;
        var property = entity.GetType().GetProperty("BranchId");
        return property?.GetValue(entity) is Guid guid ? guid : null;
    }
}
