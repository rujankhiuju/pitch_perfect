using Npgsql;

namespace Ims.IntegrationTests;

[Collection("Database")]
public sealed class RlsAndImmutabilityTests
{
    private readonly TestDatabaseFixture _fixture;

    public RlsAndImmutabilityTests(TestDatabaseFixture fixture) => _fixture = fixture;

    private static string Slug(string prefix) => prefix + "-" + Guid.NewGuid().ToString("N")[..10];

    private static async Task<long> ScalarAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, string sql,
        params (string Name, object? Value)[] parameters)
    {
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        foreach (var (name, value) in parameters) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }

    private static async Task SetTenantAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid orgId, Guid? branchId)
    {
        await using var cmd = new NpgsqlCommand(
            "SELECT set_config('app.current_org_id', @org, true), set_config('app.current_branch_id', @branch, true)", conn, tx);
        cmd.Parameters.AddWithValue("org", orgId.ToString("D"));
        cmd.Parameters.AddWithValue("branch", branchId.HasValue ? branchId.Value.ToString("D") : string.Empty);
        await cmd.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task Rls_FailsClosed_AndIsolatesTenants_AndBranchScope()
    {
        using var apiA = await TestApi.CreateReadyOrgAsync(_fixture, Slug("rls-a"));
        using var apiB = await TestApi.CreateReadyOrgAsync(_fixture, Slug("rls-b"));
        var productA = await apiA.CreateProductAsync("A-1", "Tenant A product");
        await apiB.CreateProductAsync("B-1", "Tenant B product");
        await apiA.StockInAsync(productA, 5m);
        var invoice = await apiA.PostInvoiceAsync(apiA.InvoiceBody(
            productA, idempotencyKey: "rls-invoice-" + Guid.NewGuid().ToString("N")));
        Assert.Matches("^INV-\\d{4}-\\d{3}-\\d{6}$", invoice.GetProperty("documentNumber").GetString()!);

        await using var conn = await _fixture.OpenAppConnectionAsync();

        // No tenant context: fail closed.
        Assert.Equal(0, await ScalarAsync(conn, null, "SELECT count(*) FROM identity.organizations"));
        Assert.Equal(0, await ScalarAsync(conn, null, "SELECT count(*) FROM catalog.products"));
        Assert.Equal(0, await ScalarAsync(conn, null, "SELECT count(*) FROM sales.invoices"));
        Assert.Equal(0, await ScalarAsync(conn, null, "SELECT count(*) FROM reporting.v_daily_sales"));

        // Tenant A sees only A data.
        await using (var tx = await conn.BeginTransactionAsync())
        {
            await SetTenantAsync(conn, tx, apiA.OrgId, apiA.BranchId);
            Assert.Equal(1, await ScalarAsync(conn, tx, "SELECT count(*) FROM identity.organizations"));
            Assert.Equal(1, await ScalarAsync(conn, tx, "SELECT count(*) FROM catalog.products"));
            Assert.Equal(1, await ScalarAsync(conn, tx, "SELECT count(*) FROM sales.invoices"));
            Assert.Equal(0, await ScalarAsync(conn, tx, "SELECT count(*) FROM catalog.products WHERE org_id = @org", ("org", apiB.OrgId)));
            Assert.Equal(0, await ScalarAsync(conn, tx, "SELECT count(*) FROM sales.invoices WHERE org_id = @org", ("org", apiB.OrgId)));
            Assert.Equal(1, await ScalarAsync(conn, tx, "SELECT count(*) FROM reporting.v_daily_sales"));

            // WITH CHECK: cannot write a row for another tenant.
            var crossTenantInsert = await Assert.ThrowsAsync<PostgresException>(async () =>
            {
                await using var cmd = new NpgsqlCommand(
                    "INSERT INTO catalog.categories (id, org_id, name, is_deleted, created_at, updated_at) VALUES (@id, @org, 'cross', false, now(), now())",
                    conn, tx);
                cmd.Parameters.AddWithValue("id", Guid.NewGuid());
                cmd.Parameters.AddWithValue("org", apiB.OrgId);
                await cmd.ExecuteNonQueryAsync();
            });
            Assert.Equal("42501", crossTenantInsert.SqlState);
            await tx.RollbackAsync();
        }

        // Branch-level scope applies to branch tables (invoices).
        await using (var tx = await conn.BeginTransactionAsync())
        {
            await SetTenantAsync(conn, tx, apiA.OrgId, Guid.NewGuid());
            Assert.Equal(0, await ScalarAsync(conn, tx, "SELECT count(*) FROM sales.invoices"));
            await tx.RollbackAsync();
        }
        await using (var tx = await conn.BeginTransactionAsync())
        {
            await SetTenantAsync(conn, tx, apiA.OrgId, apiA.BranchId);
            Assert.Equal(1, await ScalarAsync(conn, tx, "SELECT count(*) FROM sales.invoices"));
            await tx.RollbackAsync();
        }

        // Application role must never bypass RLS.
        await using var owner = await _fixture.OpenOwnerConnectionAsync();
        await using var roleCmd = new NpgsqlCommand(
            "SELECT rolsuper, rolbypassrls FROM pg_roles WHERE rolname = 'app_user'", owner);
        await using var reader = await roleCmd.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.False(reader.GetBoolean(0));
        Assert.False(reader.GetBoolean(1));
    }

    [Fact]
    public async Task AppendOnlyAndImmutableTables_RejectUpdateAndDelete_ForApplicationRole()
    {
        using var api = await TestApi.CreateReadyOrgAsync(_fixture, Slug("immutable"));
        var productId = await api.CreateProductAsync("IMM-1", "Immutable product");
        await api.StockInAsync(productId, 5m);
        var invoice = await api.PostInvoiceAsync(api.InvoiceBody(productId, idempotencyKey: "imm-" + Guid.NewGuid().ToString("N")));
        var invoiceId = invoice.GetProperty("invoiceId").GetGuid();

        await using var conn = await _fixture.OpenAppConnectionAsync();
        async Task ExpectImmutableAsync(string sql, params (string Name, object? Value)[] parameters)
        {
            await using var tx = await conn.BeginTransactionAsync();
            await SetTenantAsync(conn, tx, api.OrgId, api.BranchId);
            await using var cmd = new NpgsqlCommand(sql, conn, tx);
            foreach (var (name, value) in parameters) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
            var ex = await Assert.ThrowsAsync<PostgresException>(() => cmd.ExecuteNonQueryAsync());
            Assert.True(ex.SqlState is "23001" or "42501",
                $"Expected immutability/RLS violation for '{sql}', got {ex.SqlState}: {ex.MessageText}");
            await tx.RollbackAsync();
        }

        await ExpectImmutableAsync("UPDATE sales.invoices SET notes = 'tampered' WHERE id = @id", ("id", invoiceId));
        await ExpectImmutableAsync("DELETE FROM sales.invoices WHERE id = @id", ("id", invoiceId));
        await ExpectImmutableAsync("UPDATE sales.invoice_lines SET description = 'tampered' WHERE invoice_id = @id", ("id", invoiceId));
        await ExpectImmutableAsync("DELETE FROM sales.payments WHERE invoice_id = @id", ("id", invoiceId));
        await ExpectImmutableAsync("UPDATE inventory.stock_ledger SET quantity_change = 999 WHERE org_id = @org", ("org", api.OrgId));
        await ExpectImmutableAsync("UPDATE accounting.journal_lines SET debit = 0 WHERE org_id = @org", ("org", api.OrgId));
        await ExpectImmutableAsync("UPDATE shared.audit_log SET action = 'tampered' WHERE org_id = @org", ("org", api.OrgId));
        await ExpectImmutableAsync("DELETE FROM shared.audit_log WHERE org_id = @org", ("org", api.OrgId));
        await ExpectImmutableAsync("TRUNCATE TABLE shared.audit_log", Array.Empty<(string, object?)>());

        // Even the table owner is blocked by the triggers (FORCE RLS is separate, triggers fire for all roles).
        await using var owner = await _fixture.OpenOwnerConnectionAsync();
        await using var ownerCmd = new NpgsqlCommand("UPDATE sales.invoices SET notes = 'tampered' WHERE id = @id", owner);
        ownerCmd.Parameters.AddWithValue("id", invoiceId);
        var ownerEx = await Assert.ThrowsAsync<PostgresException>(() => ownerCmd.ExecuteNonQueryAsync());
        Assert.Equal("23001", ownerEx.SqlState);

        // Audit rows were written by the interceptor with who/when/org/device/entity/action/before/after.
        var auditCount = await _fixture.ScalarOwnerAsync<long>(
            "SELECT count(*) FROM shared.audit_log WHERE org_id = @org AND entity_type = 'Invoice' AND action = 'create' AND user_id IS NOT NULL AND device_id IS NOT NULL AND after_json IS NOT NULL",
            ("org", api.OrgId));
        Assert.True(auditCount >= 1);
        // Sensitive properties may appear as keys but their values must always be redacted.
        var secretsLeak = await _fixture.ScalarOwnerAsync<long>(
            """
            SELECT count(*) FROM shared.audit_log
            WHERE org_id = @org AND (
              (after_json::text LIKE '%"passwordHash":"%' AND after_json::text NOT LIKE '%"passwordHash":"[REDACTED]"%')
              OR (before_json::text LIKE '%"passwordHash":"%' AND before_json::text NOT LIKE '%"passwordHash":"[REDACTED]"%')
              OR (after_json::text LIKE '%"pinHash":"%' AND after_json::text NOT LIKE '%"pinHash":"[REDACTED]"%')
              OR (before_json::text LIKE '%"pinHash":"%' AND before_json::text NOT LIKE '%"pinHash":"[REDACTED]"%')
              OR (after_json::text LIKE '%"tokenHash":"%' AND after_json::text NOT LIKE '%"tokenHash":"[REDACTED]"%')
              OR (before_json::text LIKE '%"tokenHash":"%' AND before_json::text NOT LIKE '%"tokenHash":"[REDACTED]"%')
            )
            """,
            ("org", api.OrgId));
        Assert.Equal(0, secretsLeak);
    }
}
