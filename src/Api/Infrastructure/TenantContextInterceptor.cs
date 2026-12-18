using System.Data.Common;
using Ims.Shared.Security;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Ims.Api.Infrastructure;

/// <summary>
/// Applies the tenant to every EF Core transaction using transaction-local set_config(..., true).
/// When TenantContext has no organization, it explicitly resets the transaction-local setting to
/// an empty value so RLS predicates evaluate to false (fail closed) and never inherit a stale scope.
/// </summary>
public sealed class TenantContextInterceptor : DbTransactionInterceptor
{
    private readonly TenantContext _tenantContext;

    public TenantContextInterceptor(TenantContext tenantContext) => _tenantContext = tenantContext;

    public override DbTransaction TransactionStarted(DbConnection connection, TransactionEndEventData eventData, DbTransaction result)
    {
        ApplyTenant(connection, result);
        return result;
    }

    public override async ValueTask<DbTransaction> TransactionStartedAsync(
        DbConnection connection,
        TransactionEndEventData eventData,
        DbTransaction result,
        CancellationToken cancellationToken = default)
    {
        await ApplyTenantAsync(connection, result, cancellationToken);
        return result;
    }

    private void ApplyTenant(DbConnection connection, DbTransaction transaction)
    {
        using var command = CreateCommand(connection, transaction);
        command.ExecuteNonQuery();
    }

    private async Task ApplyTenantAsync(DbConnection connection, DbTransaction transaction, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, transaction);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private DbCommand CreateCommand(DbConnection connection, DbTransaction transaction)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT set_config('app.current_org_id', @org, true), set_config('app.current_branch_id', @branch, true)";

        var org = _tenantContext.OrgId?.ToString("D") ?? string.Empty;
        var branch = _tenantContext.OrgId is null
            ? string.Empty
            : _tenantContext.BranchId?.ToString("D") ?? string.Empty;

        var orgParameter = command.CreateParameter();
        orgParameter.ParameterName = "org";
        orgParameter.Value = org;
        command.Parameters.Add(orgParameter);

        var branchParameter = command.CreateParameter();
        branchParameter.ParameterName = "branch";
        branchParameter.Value = branch;
        command.Parameters.Add(branchParameter);

        return command;
    }
}
