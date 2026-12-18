using System.Data;
using System.Data.Common;
using Ims.Shared.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Ims.Api.Infrastructure;

/// <summary>
/// Sets app.current_org_id / app.current_branch_id with set_config(..., true) inside the active transaction.
/// Never issues a session-level SET, so pooled connections cannot leak tenant context.
/// </summary>
public sealed class DbTenantContextSetter : ITenantContextSetter
{
    private readonly DbContext _db;

    public DbTenantContextSetter(DbContext db) => _db = db;

    public async Task SetTenantAsync(Guid orgId, Guid? branchId, CancellationToken cancellationToken = default)
    {
        var transaction = _db.Database.CurrentTransaction
            ?? throw new InvalidOperationException("Tenant context must be applied inside an active database transaction.");
        var connection = _db.Database.GetDbConnection();
        var shouldClose = connection.State != ConnectionState.Open;
        if (shouldClose) await connection.OpenAsync(cancellationToken);
        try
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction.GetDbTransaction();
            command.CommandText = "SELECT set_config('app.current_org_id', @org, true), set_config('app.current_branch_id', @branch, true)";
            AddParameter(command, "org", orgId.ToString("D"));
            AddParameter(command, "branch", branchId.HasValue ? branchId.Value.ToString("D") : string.Empty);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            if (shouldClose) await connection.CloseAsync();
        }
    }

    private static void AddParameter(DbCommand command, string name, string value)
    {
        var p = command.CreateParameter();
        p.ParameterName = name;
        p.Value = value;
        command.Parameters.Add(p);
    }
}
