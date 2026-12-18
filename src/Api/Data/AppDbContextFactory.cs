using Ims.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Ims.Api.Data;

/// <summary>Design-time factory used by `dotnet ef migrations` with the migrator/owner connection.</summary>
public sealed class AppDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        var configured = Environment.GetEnvironmentVariable("IMS_MIGRATION_CONNECTION")
            ?? Environment.GetEnvironmentVariable("ConnectionStrings__Migration")
            ?? throw new InvalidOperationException(
                "Set IMS_MIGRATION_CONNECTION (or ConnectionStrings__Migration) to the app_migrator connection string before running EF Core commands.");
        var connectionString = EnvironmentPlaceholders.Expand(configured)
            ?? throw new InvalidOperationException("The migration connection string is empty.");
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(connectionString)
            .Options;
        return new AppDbContext(options, NullDomainEventDispatcher.Instance, NullAuditContext.Instance);
    }
}
