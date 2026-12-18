using Ims.Api.Data;
using Ims.Api.Infrastructure;
using Ims.Shared.Security;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Ims.IntegrationTests;

[Collection("Database")]
public sealed class Step2TenancyTests
{
    private readonly TestDatabaseFixture _fixture;

    public Step2TenancyTests(TestDatabaseFixture fixture) => _fixture = fixture;

    private static string Slug(string prefix) => prefix + "-" + Guid.NewGuid().ToString("N")[..10];

    private static async Task<long> ScalarAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, string sql,
        params (string Name, object? Value)[] parameters)
    {
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        foreach (var (name, value) in parameters) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }

    private static async Task<int> ExecuteAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string sql,
        params (string Name, object? Value)[] parameters)
    {
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        foreach (var (name, value) in parameters) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return await cmd.ExecuteNonQueryAsync();
    }

    private static async Task SetTenantAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid orgId, Guid? branchId)
    {
        await using var cmd = new NpgsqlCommand(
            "SELECT set_config('app.current_org_id', @org, true), set_config('app.current_branch_id', @branch, true)", conn, tx);
        cmd.Parameters.AddWithValue("org", orgId.ToString("D"));
        cmd.Parameters.AddWithValue("branch", branchId.HasValue ? branchId.Value.ToString("D") : string.Empty);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task ExpectRlsViolationAsync(NpgsqlConnection conn, Guid orgId, Guid? branchId, string sql,
        params (string Name, object? Value)[] parameters)
    {
        await using var tx = await conn.BeginTransactionAsync();
        await SetTenantAsync(conn, tx, orgId, branchId);
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        foreach (var (name, value) in parameters) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        var ex = await Assert.ThrowsAsync<PostgresException>(() => cmd.ExecuteNonQueryAsync());
        Assert.Equal("42501", ex.SqlState);
        await tx.RollbackAsync();
    }

    private static async Task<Guid> InsertDeviceAsTenantAsync(NpgsqlConnection conn, Guid orgId, Guid branchId, string name)
    {
        var id = Guid.NewGuid();
        await using var tx = await conn.BeginTransactionAsync();
        await SetTenantAsync(conn, tx, orgId, branchId);
        var rows = await ExecuteAsync(conn, tx,
            "INSERT INTO identity.devices (id, org_id, branch_id, name, token_hash) VALUES (@id, @org, @branch, @name, @hash)",
            ("id", id), ("org", orgId), ("branch", branchId), ("name", name), ("hash", "hash-" + id.ToString("N")));
        Assert.Equal(1, rows);
        await tx.CommitAsync();
        return id;
    }

    [Fact]
    public async Task Step2Migration_AppliesCleanly_WithRequiredSchemaAndForcedRls()
    {
        await using var conn = await _fixture.OpenOwnerConnectionAsync();

        Assert.Equal(1, await ScalarAsync(conn, null,
            "SELECT count(*) FROM \"__EFMigrationsHistory\" WHERE \"MigrationId\" = '20261218182904_Step2TenancyAndIdentitySchema'"));

        var required = new Dictionary<(string Schema, string Table), string[]>
        {
            [("identity", "organizations")] = new[]
            {
                "id", "display_name", "legal_name", "pan", "vat_registered", "vat_number", "address",
                "phone", "email", "invoice_header_note", "logo_url", "setup_complete", "created_at", "updated_at"
            },
            [("identity", "store_settings")] = new[]
            {
                "org_id", "business_type", "prices_vat_inclusive", "default_vat_rate", "payment_methods",
                "receipt_width_mm", "default_invoice_series", "created_at", "updated_at"
            },
            [("identity", "branches")] = new[] { "id", "org_id", "name", "code" },
            [("inventory", "warehouses")] = new[] { "id", "org_id", "branch_id", "name", "allow_negative" },
            [("identity", "roles")] = new[] { "id", "org_id", "name", "permissions" },
            [("identity", "users")] = new[] { "id", "org_id", "branch_id", "email", "password_hash", "role_id", "active" },
            [("identity", "devices")] = new[] { "id", "org_id", "branch_id", "name", "token_hash" },
            [("identity", "refresh_tokens")] = new[] { "token_hash", "family_id", "expires_at", "revoked_at", "replaced_by_token_id" }
        };

        foreach (var ((schema, table), columns) in required)
        {
            var actual = new HashSet<string>();
            await using var cmd = new NpgsqlCommand(
                "SELECT column_name FROM information_schema.columns WHERE table_schema = @schema AND table_name = @table", conn);
            cmd.Parameters.AddWithValue("schema", schema);
            cmd.Parameters.AddWithValue("table", table);
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync()) actual.Add(reader.GetString(0));
            Assert.True(actual.Count > 0, $"Table {schema}.{table} is missing.");
            foreach (var column in columns)
                Assert.True(actual.Contains(column), $"Column {schema}.{table}.{column} is missing.");
        }

        Assert.Equal("org_id", await ScalarStringAsync(conn,
            "SELECT column_name FROM information_schema.key_column_usage WHERE table_schema = 'identity' AND table_name = 'store_settings' AND constraint_name = 'PK_store_settings'"));
        Assert.Equal("jsonb", await ScalarStringAsync(conn,
            "SELECT data_type FROM information_schema.columns WHERE table_schema = 'identity' AND table_name = 'store_settings' AND column_name = 'payment_methods'"));
        Assert.Equal("jsonb", await ScalarStringAsync(conn,
            "SELECT data_type FROM information_schema.columns WHERE table_schema = 'identity' AND table_name = 'roles' AND column_name = 'permissions'"));
        Assert.Equal("numeric", await ScalarStringAsync(conn,
            "SELECT data_type FROM information_schema.columns WHERE table_schema = 'identity' AND table_name = 'store_settings' AND column_name = 'default_vat_rate'"));
        Assert.Equal(80, await ScalarAsync(conn, null,
            "SELECT regexp_replace(column_default, '[^0-9]', '', 'g')::bigint FROM information_schema.columns WHERE table_schema = 'identity' AND table_name = 'store_settings' AND column_name = 'receipt_width_mm'"));

        // Every tenant base table must have ENABLE + FORCE RLS and a tenant_isolation policy with USING + WITH CHECK.
        var unbounded = await ScalarAsync(conn, null, """
            SELECT count(*)
            FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE c.relkind = 'r'
              AND n.nspname IN ('identity','catalog','inventory','sales','purchase','accounting','sync','shared')
              AND (NOT c.relrowsecurity OR NOT c.relforcerowsecurity)
            """);
        Assert.Equal(0, unbounded);
        var tenantTables = await ScalarAsync(conn, null, """
            SELECT count(*)
            FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE c.relkind = 'r'
              AND n.nspname IN ('identity','catalog','inventory','sales','purchase','accounting','sync','shared')
            """);
        Assert.True(tenantTables > 0);

        var badPolicies = await ScalarAsync(conn, null, """
            SELECT count(*)
            FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            LEFT JOIN pg_policies p
              ON p.schemaname = n.nspname AND p.tablename = c.relname AND p.policyname = 'tenant_isolation'
            WHERE c.relkind = 'r'
              AND n.nspname IN ('identity','catalog','inventory','sales','purchase','accounting','sync','shared')
              AND (p.qual IS NULL OR p.with_check IS NULL
                   OR p.qual NOT LIKE '%current_setting%' OR p.with_check NOT LIKE '%current_setting%')
            """);
        Assert.Equal(0, badPolicies);
    }

    private static async Task<string?> ScalarStringAsync(NpgsqlConnection conn, string sql,
        params (string Name, object? Value)[] parameters)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (name, value) in parameters) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return await cmd.ExecuteScalarAsync() as string;
    }

    [Fact]
    public async Task OrgA_CannotReadInsertUpdateDelete_OrgBRows_OnStep2TenantTables()
    {
        using var apiA = await TestApi.CreateReadyOrgAsync(_fixture, Slug("step2-a"));
        using var apiB = await TestApi.CreateReadyOrgAsync(_fixture, Slug("step2-b"));
        var (orgC, _) = await _fixture.CreateOrganizationAsync(Slug("step2-c"));
        Assert.NotNull(apiA.BranchId);
        Assert.NotNull(apiB.BranchId);

        await using var conn = await _fixture.OpenAppConnectionAsync();
        var deviceA = await InsertDeviceAsTenantAsync(conn, apiA.OrgId, apiA.BranchId!.Value, "Device A");
        var deviceB = await InsertDeviceAsTenantAsync(conn, apiB.OrgId, apiB.BranchId!.Value, "Device B");
        var roleB = await _fixture.ScalarOwnerAsync<Guid>(
            "SELECT id FROM identity.roles WHERE org_id = @org AND name = 'admin'", ("org", apiB.OrgId));
        var userB = await _fixture.ScalarOwnerAsync<Guid>(
            "SELECT id FROM identity.users WHERE org_id = @org LIMIT 1", ("org", apiB.OrgId));
        var warehouseB = await _fixture.ScalarOwnerAsync<Guid>(
            "SELECT id FROM inventory.warehouses WHERE org_id = @org LIMIT 1", ("org", apiB.OrgId));
        var storeTypeB = await _fixture.ScalarOwnerAsync<string>(
            "SELECT business_type FROM identity.store_settings WHERE org_id = @org", ("org", apiB.OrgId));
        var roleNameB = await _fixture.ScalarOwnerAsync<string>(
            "SELECT name FROM identity.roles WHERE id = @id", ("id", roleB));
        var userEmailB = await _fixture.ScalarOwnerAsync<string>(
            "SELECT email FROM identity.users WHERE id = @id", ("id", userB));
        var warehouseNameB = await _fixture.ScalarOwnerAsync<string>(
            "SELECT name FROM inventory.warehouses WHERE id = @id", ("id", warehouseB));

        await using (var tx = await conn.BeginTransactionAsync())
        {
            await SetTenantAsync(conn, tx, apiA.OrgId, apiA.BranchId);
            Assert.Equal(1, await ScalarAsync(conn, tx, "SELECT count(*) FROM identity.organizations WHERE id = @org", ("org", apiA.OrgId)));
            Assert.Equal(0, await ScalarAsync(conn, tx, "SELECT count(*) FROM identity.organizations WHERE id = @org", ("org", apiB.OrgId)));
            Assert.Equal(1, await ScalarAsync(conn, tx, "SELECT count(*) FROM identity.store_settings WHERE org_id = @org", ("org", apiA.OrgId)));
            Assert.Equal(0, await ScalarAsync(conn, tx, "SELECT count(*) FROM identity.store_settings WHERE org_id = @org", ("org", apiB.OrgId)));
            Assert.Equal(0, await ScalarAsync(conn, tx, "SELECT count(*) FROM identity.roles WHERE org_id = @org", ("org", apiB.OrgId)));
            Assert.Equal(0, await ScalarAsync(conn, tx, "SELECT count(*) FROM identity.users WHERE org_id = @org", ("org", apiB.OrgId)));
            Assert.Equal(0, await ScalarAsync(conn, tx, "SELECT count(*) FROM identity.devices WHERE org_id = @org", ("org", apiB.OrgId)));
            Assert.Equal(0, await ScalarAsync(conn, tx, "SELECT count(*) FROM identity.branches WHERE org_id = @org", ("org", apiB.OrgId)));
            Assert.Equal(0, await ScalarAsync(conn, tx, "SELECT count(*) FROM inventory.warehouses WHERE org_id = @org", ("org", apiB.OrgId)));
            Assert.Equal(1, await ScalarAsync(conn, tx, "SELECT count(*) FROM identity.devices WHERE id = @id", ("id", deviceA)));

            // RLS USING predicates make org B rows invisible to UPDATE/DELETE, so zero rows can be affected.
            Assert.Equal(0, await ExecuteAsync(conn, tx,
                "UPDATE identity.store_settings SET business_type = 'hijacked' WHERE org_id = @org", ("org", apiB.OrgId)));
            Assert.Equal(0, await ExecuteAsync(conn, tx,
                "DELETE FROM identity.store_settings WHERE org_id = @org", ("org", apiB.OrgId)));
            Assert.Equal(0, await ExecuteAsync(conn, tx,
                "UPDATE identity.roles SET name = 'hijacked' WHERE id = @id", ("id", roleB)));
            Assert.Equal(0, await ExecuteAsync(conn, tx,
                "DELETE FROM identity.roles WHERE id = @id", ("id", roleB)));
            Assert.Equal(0, await ExecuteAsync(conn, tx,
                "UPDATE identity.users SET email = 'hijacked@example.test' WHERE id = @id", ("id", userB)));
            Assert.Equal(0, await ExecuteAsync(conn, tx,
                "DELETE FROM identity.users WHERE id = @id", ("id", userB)));
            Assert.Equal(0, await ExecuteAsync(conn, tx,
                "UPDATE identity.devices SET name = 'hijacked' WHERE id = @id", ("id", deviceB)));
            Assert.Equal(0, await ExecuteAsync(conn, tx,
                "DELETE FROM identity.devices WHERE id = @id", ("id", deviceB)));
            Assert.Equal(0, await ExecuteAsync(conn, tx,
                "UPDATE inventory.warehouses SET name = 'hijacked' WHERE id = @id", ("id", warehouseB)));
            Assert.Equal(0, await ExecuteAsync(conn, tx,
                "DELETE FROM inventory.warehouses WHERE id = @id", ("id", warehouseB)));
            await tx.RollbackAsync();
        }

        // WITH CHECK rejects writes whose new row belongs to another tenant on every Step 2 tenant table.
        await ExpectRlsViolationAsync(conn, apiA.OrgId, apiA.BranchId,
            "INSERT INTO identity.roles (id, org_id, name, permissions) VALUES (@id, @org, 'step2-cross', '[]'::jsonb)",
            ("id", Guid.NewGuid()), ("org", apiB.OrgId));
        await ExpectRlsViolationAsync(conn, apiA.OrgId, apiA.BranchId,
            "INSERT INTO identity.devices (id, org_id, branch_id, name, token_hash) VALUES (@id, @org, @branch, 'cross', @hash)",
            ("id", Guid.NewGuid()), ("org", apiB.OrgId), ("branch", apiB.BranchId!.Value), ("hash", "cross-" + Guid.NewGuid().ToString("N")));
        await ExpectRlsViolationAsync(conn, apiA.OrgId, apiA.BranchId,
            """
            INSERT INTO identity.users
                (id, org_id, branch_id, email, full_name, password_hash, pin_hash, role_id, active, created_at, updated_at)
            VALUES
                (@id, @org, NULL, @email, 'Cross tenant', 'hash', NULL, @role, true, now(), now())
            """,
            ("id", Guid.NewGuid()), ("org", apiB.OrgId), ("email", $"cross-{Guid.NewGuid():N}@example.test"), ("role", roleB));
        await ExpectRlsViolationAsync(conn, apiA.OrgId, apiA.BranchId,
            """
            INSERT INTO identity.store_settings
                (org_id, business_type, prices_vat_inclusive, default_vat_rate, payment_methods,
                 receipt_width_mm, default_invoice_series, allow_negative_stock, created_at, updated_at)
            VALUES
                (@org, 'retail', true, 13, '["cash"]'::jsonb, 80, 'INV', false, now(), now())
            """,
            ("org", orgC));
        await ExpectRlsViolationAsync(conn, apiA.OrgId, apiA.BranchId,
            """
            INSERT INTO inventory.warehouses
                (id, name, is_default, is_active, is_deleted, created_at, updated_at, org_id, branch_id, allow_negative)
            VALUES
                (@id, 'Cross warehouse', false, true, false, now(), now(), @org, @branch, false)
            """,
            ("id", Guid.NewGuid()), ("org", apiB.OrgId), ("branch", apiB.BranchId!.Value));
        await ExpectRlsViolationAsync(conn, apiA.OrgId, apiA.BranchId,
            "UPDATE identity.store_settings SET org_id = @newOrg WHERE org_id = @ownOrg",
            ("newOrg", orgC), ("ownOrg", apiA.OrgId));

        // Org B rows are intact.
        Assert.Equal(storeTypeB, await _fixture.ScalarOwnerAsync<string>(
            "SELECT business_type FROM identity.store_settings WHERE org_id = @org", ("org", apiB.OrgId)));
        Assert.Equal(roleNameB, await _fixture.ScalarOwnerAsync<string>(
            "SELECT name FROM identity.roles WHERE id = @id", ("id", roleB)));
        Assert.Equal(userEmailB, await _fixture.ScalarOwnerAsync<string>(
            "SELECT email FROM identity.users WHERE id = @id", ("id", userB)));
        Assert.Equal(warehouseNameB, await _fixture.ScalarOwnerAsync<string>(
            "SELECT name FROM inventory.warehouses WHERE id = @id", ("id", warehouseB)));
    }

    [Fact]
    public async Task EmptyTenant_FailsClosed_OnStep2Tables_AsAppUser()
    {
        using var api = await TestApi.CreateReadyOrgAsync(_fixture, Slug("step2-empty"));
        await using var conn = await _fixture.OpenAppConnectionAsync();
        foreach (var table in new[]
                 {
                     "identity.organizations", "identity.store_settings", "identity.branches",
                     "identity.roles", "identity.users", "identity.devices", "inventory.warehouses"
                 })
        {
            Assert.Equal(0, await ScalarAsync(conn, null, $"SELECT count(*) FROM {table}"));
        }
        Assert.True(api.OrgId != Guid.Empty);
    }

    [Fact]
    public async Task TenantContextInterceptor_AppliesTransactionLocalSetConfig_AndFailsClosedWhenEmpty()
    {
        using var apiA = await TestApi.CreateReadyOrgAsync(_fixture, Slug("step2-int-a"));
        using var apiB = await TestApi.CreateReadyOrgAsync(_fixture, Slug("step2-int-b"));

        var emptyOptions = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(_fixture.AppConnectionString)
            .AddInterceptors(new TenantContextInterceptor(new TenantContext(null, null, null)))
            .Options;
        await using (var emptyDb = new AppDbContext(emptyOptions, NullDomainEventDispatcher.Instance, NullAuditContext.Instance))
        {
            await using var tx = await emptyDb.Database.BeginTransactionAsync();
            Assert.Equal(0, await emptyDb.Organizations.CountAsync());
            Assert.Equal(0, await emptyDb.StoreSettings.CountAsync());
            Assert.Equal(0, await emptyDb.Roles.CountAsync());
            Assert.Equal(0, await emptyDb.Users.CountAsync());
            Assert.Equal(0, await emptyDb.Devices.CountAsync());
            await tx.RollbackAsync();
        }

        var scopedOptions = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(_fixture.AppConnectionString)
            .AddInterceptors(new TenantContextInterceptor(new TenantContext(apiA.OrgId, null, null)))
            .Options;
        await using (var scopedDb = new AppDbContext(scopedOptions, NullDomainEventDispatcher.Instance, NullAuditContext.Instance))
        {
            await using (var tx = await scopedDb.Database.BeginTransactionAsync())
            {
                var orgIds = await scopedDb.Organizations.Select(o => o.Id).ToListAsync();
                Assert.Equal(new[] { apiA.OrgId }, orgIds);
                Assert.Equal(1, await scopedDb.StoreSettings.CountAsync(s => s.OrgId == apiA.OrgId));
                Assert.Equal(0, await scopedDb.StoreSettings.CountAsync(s => s.OrgId == apiB.OrgId));
                Assert.True(await scopedDb.Roles.AllAsync(r => r.OrgId == apiA.OrgId));
                Assert.True(await scopedDb.Users.AllAsync(u => u.OrgId == apiA.OrgId));
                Assert.True(await scopedDb.Devices.AllAsync(d => d.OrgId == apiA.OrgId));
                await tx.CommitAsync();
            }

            // set_config(..., true) is transaction-local: after commit the connection has no tenant scope.
            Assert.Equal(0, await scopedDb.Organizations.CountAsync());
            Assert.Equal(0, await scopedDb.StoreSettings.CountAsync());
        }
    }

    [Fact]
    public void Step2MigrationAndBootstrapSeed_ContainNoStoreSpecificIdentityOrPreferences()
    {
        var root = TestDatabaseFixture.FindRepoRoot();
        var migrationFile = Directory.GetFiles(Path.Combine(root, "src", "Api", "Migrations"), "*_Step2TenancyAndIdentitySchema.cs").Single();
        var migration = File.ReadAllText(migrationFile);
        Assert.DoesNotContain("INSERT INTO identity.organizations", migration, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("INSERT INTO identity.store_settings", migration, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("INSERT INTO identity.branches", migration, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("INSERT INTO inventory.warehouses", migration, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("'Kathmandu", migration, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Test Store", migration, StringComparison.OrdinalIgnoreCase);

        var bootstrap = File.ReadAllText(Path.Combine(root, "src", "Api", "ApiBootstrapper.cs"));
        foreach (var property in new[]
                 {
                     "DisplayName", "LegalName", "Pan", "VatRegistered", "VatNumber", "Address",
                     "InvoiceHeaderNote", "LogoUrl", "BusinessType", "PricesVatInclusive",
                     "DefaultVatRate", "PaymentMethods", "ReceiptWidthMm", "DefaultInvoiceSeries"
                 })
        {
            Assert.DoesNotContain($"{property} =", bootstrap);
        }
    }
}
