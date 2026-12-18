using Ims.Api.Data;
using Ims.Api.Infrastructure;
using Ims.Modules.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Ims.Api;

/// <summary>
/// Explicit bootstrap command (`dotnet run --project src/Api -- --bootstrap`): runs EF migrations as the
/// owner/migrator role and seeds a placeholder organization + admin user with setup_complete = false.
/// Never seeds store identity, PAN/VAT, addresses, preferences or receipt headers.
/// </summary>
public static class ApiBootstrapper
{
    public static async Task RunAsync(IServiceProvider services, IConfiguration configuration, ILogger logger, CancellationToken cancellationToken = default)
    {
        var migrationConnection = EnvironmentPlaceholders.Expand(
            configuration.GetConnectionString("Migration")
            ?? configuration["IMS_MIGRATION_CONNECTION"])
            ?? throw new InvalidOperationException("ConnectionStrings:Migration (or IMS_MIGRATION_CONNECTION) is not configured.");
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(migrationConnection)
            .Options;
        await using var db = new AppDbContext(options, NullDomainEventDispatcher.Instance, NullAuditContext.Instance);
        await db.Database.MigrateAsync(cancellationToken);
        logger.LogInformation("Database migrations applied.");

        if (!configuration.GetValue("Seed:Enabled", true)) return;

        var slug = (configuration["Seed:OrganizationSlug"] ?? "demo").Trim().ToLowerInvariant();
        var email = (configuration["Seed:AdminEmail"] ?? "admin@demo.local").Trim().ToLowerInvariant();
        var password = configuration["Seed:AdminPassword"] ?? "DevPassword!123";
        var pin = configuration["Seed:AdminPin"] ?? "1234";
        var fullName = configuration["Seed:AdminName"] ?? "Administrator";

        var exists = await db.Organizations.AsNoTracking().AnyAsync(o => o.Slug == slug, cancellationToken);
        if (exists)
        {
            logger.LogInformation("Seed organization '{Slug}' already exists; skipping seed.", slug);
            return;
        }

        var hasher = new Argon2PasswordHasher(Options.Create(new Argon2Options()));
        var now = DateTimeOffset.UtcNow;
        var org = new Organization
        {
            Slug = slug,
            SetupComplete = false,
            CreatedAt = now,
            UpdatedAt = now
        };
        var roles = IdentityRoles.CreateDefaultRoles(org.Id);
        var adminRole = roles.Single(r => r.Name == Ims.Shared.Security.Permissions.RoleAdmin);
        var user = new User
        {
            OrgId = org.Id,
            Email = email,
            FullName = fullName,
            PasswordHash = await hasher.HashAsync(password, cancellationToken),
            PinHash = await hasher.HashAsync(pin, cancellationToken),
            RoleId = adminRole.Id,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now
        };
        db.Organizations.Add(org);
        db.Roles.AddRange(roles);
        db.Users.Add(user);
        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation("Seeded placeholder organization '{Slug}' (setup_complete=false) and admin user '{Email}'.", slug, email);
    }
}
