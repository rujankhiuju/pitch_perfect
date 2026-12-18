using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Ims.Api.Data;
using Ims.Api.Infrastructure;
using Ims.Modules.Identity;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Ims.IntegrationTests;

public sealed class TestDatabaseFixture : IAsyncLifetime
{
    private PostgreSqlContainer _container = null!;
    private readonly Dictionary<string, string?> _previousEnv = new();

    public string OwnerConnectionString { get; private set; } = string.Empty;
    public string AppConnectionString { get; private set; } = string.Empty;
    public WebApplicationFactory<Program> Factory { get; private set; } = null!;
    public string DataProtectionKeyPath { get; } = Path.Combine(Path.GetTempPath(), "ims-tests-dp-" + Guid.NewGuid().ToString("N"));

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    public async Task InitializeAsync()
    {
        _container = new PostgreSqlBuilder("postgres:16")
            .WithDatabase("postgres")
            .WithUsername("postgres")
            .WithPassword("postgres")
            .Build();
        await _container.StartAsync();

        var port = _container.GetMappedPublicPort(5432);
        var superConn = $"Host=127.0.0.1;Port={port};Database=postgres;Username=postgres;Password=postgres;Include Error Detail=true";

        await using (var conn = new NpgsqlConnection(superConn))
        {
            await conn.OpenAsync();
            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = """
                    DO $$
                    BEGIN
                      IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'app_migrator') THEN
                        CREATE ROLE app_migrator LOGIN PASSWORD 'app_migrator_dev' CREATEDB BYPASSRLS;
                      END IF;
                      IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'app_user') THEN
                        CREATE ROLE app_user LOGIN PASSWORD 'app_user_dev' NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE;
                      END IF;
                    END
                    $$;
                    """;
                await cmd.ExecuteNonQueryAsync();
            }
            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "ALTER ROLE app_user NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE";
                await cmd.ExecuteNonQueryAsync();
            }
            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "CREATE DATABASE ims OWNER app_migrator";
                await cmd.ExecuteNonQueryAsync();
            }
        }

        OwnerConnectionString = $"Host=127.0.0.1;Port={port};Database=ims;Username=app_migrator;Password=app_migrator_dev;Include Error Detail=true";
        AppConnectionString = $"Host=127.0.0.1;Port={port};Database=ims;Username=app_user;Password=app_user_dev;Include Error Detail=true";

        var ownerOptions = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(OwnerConnectionString).Options;
        await using (var db = new AppDbContext(ownerOptions, NullDomainEventDispatcher.Instance, NullAuditContext.Instance))
        {
            await db.Database.MigrateAsync();
        }

        var root = FindRepoRoot();
        var env = new Dictionary<string, string?>
        {
            ["ConnectionStrings__Default"] = AppConnectionString,
            ["ConnectionStrings__Migration"] = OwnerConnectionString,
            ["Jwt__SigningKey"] = "integration-test-signing-key-0123456789abcdef",
            ["Jwt__Issuer"] = "ims-api",
            ["Jwt__Audience"] = "ims-web",
            ["Outbox__Enabled"] = "false",
            ["NepaliCalendar__CalendarPath"] = Path.Combine(root, "src", "Api", "Data", "bs-calendar.json"),
            ["RateLimiting__LoginPermitLimit"] = "10000",
            ["RateLimiting__PinPermitLimit"] = "10000",
            ["RateLimiting__SyncPermitLimit"] = "10000",
            ["Logging__LogLevel__Default"] = "Warning",
            ["Logging__LogLevel__Microsoft.AspNetCore"] = "Warning",
            ["Serilog__MinimumLevel__Default"] = "Warning",
            ["Serilog__MinimumLevel__Override__Microsoft.AspNetCore"] = "Warning",
            ["Serilog__MinimumLevel__Override__Microsoft.EntityFrameworkCore.Database.Command"] = "Warning",
            ["ASPNETCORE_ENVIRONMENT"] = "Testing"
        };
        foreach (var kv in env)
        {
            _previousEnv[kv.Key] = Environment.GetEnvironmentVariable(kv.Key);
            Environment.SetEnvironmentVariable(kv.Key, kv.Value);
        }

        Directory.CreateDirectory(DataProtectionKeyPath);
        Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(env.Select(kv => new KeyValuePair<string, string?>(kv.Key.Replace("__", ":"), kv.Value)));
            });
            ConfigureDataProtection(builder);
        });
        using var client = Factory.CreateClient();
        var health = await client.GetAsync("/health");
        health.EnsureSuccessStatusCode();
        var ready = await client.GetAsync("/health/ready");
        ready.EnsureSuccessStatusCode();
    }

    public async Task DisposeAsync()
    {
        if (Factory is not null) await Factory.DisposeAsync();
        foreach (var kv in _previousEnv)
            Environment.SetEnvironmentVariable(kv.Key, kv.Value);
        if (_container is not null) await _container.DisposeAsync();
        try { if (Directory.Exists(DataProtectionKeyPath)) Directory.Delete(DataProtectionKeyPath, recursive: true); } catch { /* best effort */ }
    }

    public WebApplicationFactory<Program> CreateDerivedFactory(Action<IServiceCollection> configureServices)
    {
        return Factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureServices(configureServices);
            ConfigureDataProtection(builder);
        });
    }

    private void ConfigureDataProtection(IWebHostBuilder builder)
    {
        builder.ConfigureServices(services =>
        {
            services.AddDataProtection()
                .PersistKeysToFileSystem(new DirectoryInfo(DataProtectionKeyPath))
                .SetApplicationName("ims-integration-tests");
        });
    }

    public static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Ims.slnx"))) return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Repository root containing Ims.slnx was not found.");
    }

    public async Task<(Guid OrgId, Guid UserId)> CreateOrganizationAsync(string slug, string? role = null, string? email = null, string password = "TestPass!123")
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(OwnerConnectionString).Options;
        await using var db = new AppDbContext(options, NullDomainEventDispatcher.Instance, NullAuditContext.Instance);
        var now = DateTimeOffset.UtcNow;
        var org = new Organization
        {
            Slug = slug,
            SetupComplete = false,
            CreatedAt = now,
            UpdatedAt = now
        };
        var hasher = new Argon2PasswordHasher(Options.Create(new Argon2Options
        {
            MemorySizeKib = 4096,
            Iterations = 2,
            Parallelism = 1,
            HashSize = 32,
            SaltSize = 16
        }));
        var roles = IdentityRoles.CreateDefaultRoles(org.Id).ToList();
        var requestedRole = role ?? Ims.Shared.Security.Permissions.RoleAdmin;
        var roleEntity = roles.FirstOrDefault(r => r.Name == requestedRole);
        if (roleEntity is null)
        {
            roleEntity = IdentityRoles.Create(org.Id, requestedRole);
            roles.Add(roleEntity);
        }
        var user = new User
        {
            OrgId = org.Id,
            Email = (email ?? $"admin@{slug}.test").ToLowerInvariant(),
            FullName = "Test Administrator",
            PasswordHash = await hasher.HashAsync(password),
            PinHash = await hasher.HashAsync("2468"),
            RoleId = roleEntity.Id,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now
        };
        db.Organizations.Add(org);
        db.Roles.AddRange(roles);
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return (org.Id, user.Id);
    }

    public async Task<Guid> CreateUserAsync(Guid orgId, string email, string role, string password = "TestPass!123")
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(OwnerConnectionString).Options;
        await using var db = new AppDbContext(options, NullDomainEventDispatcher.Instance, NullAuditContext.Instance);
        var now = DateTimeOffset.UtcNow;
        var hasher = new Argon2PasswordHasher(Options.Create(new Argon2Options
        {
            MemorySizeKib = 4096,
            Iterations = 2,
            Parallelism = 1,
            HashSize = 32,
            SaltSize = 16
        }));
        var roleEntity = await db.Roles.SingleOrDefaultAsync(r => r.OrgId == orgId && r.Name == role);
        if (roleEntity is null)
        {
            roleEntity = IdentityRoles.Create(orgId, role);
            db.Roles.Add(roleEntity);
        }
        var user = new User
        {
            OrgId = orgId,
            Email = email.ToLowerInvariant(),
            FullName = role + " user",
            PasswordHash = await hasher.HashAsync(password),
            PinHash = await hasher.HashAsync("2468"),
            RoleId = roleEntity.Id,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user.Id;
    }

    public async Task<NpgsqlConnection> OpenAppConnectionAsync()
    {
        var conn = new NpgsqlConnection(AppConnectionString);
        await conn.OpenAsync();
        return conn;
    }

    public async Task<NpgsqlConnection> OpenOwnerConnectionAsync()
    {
        var conn = new NpgsqlConnection(OwnerConnectionString);
        await conn.OpenAsync();
        return conn;
    }

    public async Task<T> ScalarOwnerAsync<T>(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var conn = await OpenOwnerConnectionAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (name, value) in parameters) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        var result = await cmd.ExecuteScalarAsync();
        return (T)Convert.ChangeType(result!, typeof(T));
    }

    public async Task ExecuteOwnerAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var conn = await OpenOwnerConnectionAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (name, value) in parameters) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task<T> WithAppTenantAsync<T>(Guid orgId, Guid? branchId, Func<NpgsqlConnection, NpgsqlTransaction, Task<T>> action)
    {
        await using var conn = await OpenAppConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await using (var set = new NpgsqlCommand("SELECT set_config('app.current_org_id', @org, true), set_config('app.current_branch_id', @branch, true)", conn, tx))
        {
            set.Parameters.AddWithValue("org", orgId.ToString("D"));
            set.Parameters.AddWithValue("branch", branchId.HasValue ? branchId.Value.ToString("D") : string.Empty);
            await set.ExecuteNonQueryAsync();
        }
        var result = await action(conn, tx);
        await tx.CommitAsync();
        return result;
    }
}

[CollectionDefinition("Database")]
public sealed class DatabaseCollection : ICollectionFixture<TestDatabaseFixture>
{
}

public sealed class TestApi : IDisposable
{
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    public HttpClient Http { get; }
    public Guid DeviceId { get; } = Guid.NewGuid();
    public string AccessToken { get; private set; } = string.Empty;
    public string RefreshToken { get; private set; } = string.Empty;
    public Guid OrgId { get; private set; }
    public Guid? BranchId { get; private set; }
    public Guid? WarehouseId { get; private set; }
    public string Slug { get; }
    public string Email { get; }
    public string Password { get; }

    private TestApi(TestDatabaseFixture fixture, string slug, string email, string password)
    {
        Http = fixture.Factory.CreateClient();
        Slug = slug;
        Email = email;
        Password = password;
    }

    public static async Task<TestApi> LoginAsync(TestDatabaseFixture fixture, string slug, string? email = null, string password = "TestPass!123")
    {
        var actualEmail = email ?? $"admin@{slug}.test";
        var api = new TestApi(fixture, slug, actualEmail, password);
        var response = await api.SendAsync(HttpMethod.Post, "/api/v1/auth/login",
            new { organizationSlug = slug, email = actualEmail, password }, authenticate: false);
        var body = await api.ReadJsonAsync(response);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"Login failed: {response.StatusCode} {body}");
        api.AccessToken = body.GetProperty("accessToken").GetString()!;
        api.RefreshToken = body.GetProperty("refreshToken").GetString()!;
        api.OrgId = body.GetProperty("user").GetProperty("orgId").GetGuid();
        return api;
    }

    public static async Task<TestApi> CreateReadyOrgAsync(
        TestDatabaseFixture fixture,
        string slug,
        bool pricesVatInclusive = true,
        bool allowNegativeStock = false,
        string displayName = "Test Store",
        int receiptWidthMm = 80,
        string defaultInvoiceSeries = "INV")
    {
        await fixture.CreateOrganizationAsync(slug);
        var api = await LoginAsync(fixture, slug);
        await api.CompleteSetupAsync(pricesVatInclusive, allowNegativeStock, displayName, receiptWidthMm, defaultInvoiceSeries);
        return api;
    }

    public async Task CompleteSetupAsync(bool pricesVatInclusive = true, bool allowNegativeStock = false,
        string displayName = "Test Store", int receiptWidthMm = 80, string defaultInvoiceSeries = "INV")
    {
        var body = new
        {
            identity = new
            {
                displayName,
                legalName = displayName + " Pvt Ltd",
                pan = "123456789",
                vatRegistered = true,
                vatNumber = "123456789",
                address = "Kathmandu, Nepal",
                phone = "9800000000",
                email = "store@example.test",
                invoiceHeaderNote = "Thank you for shopping",
                logoUrl = (string?)null
            },
            preferences = new
            {
                businessType = "retail",
                pricesVatInclusive,
                defaultVatRate = 13m,
                enabledPaymentMethods = new[] { "cash", "card" },
                receiptWidthMm,
                defaultInvoiceSeries,
                allowNegativeStock
            },
            defaults = new
            {
                branchName = "Main Branch",
                branchCode = "MAIN",
                warehouseName = "Main Warehouse",
                allowNegativeStock
            }
        };
        var response = await SendAsync(HttpMethod.Post, "/api/v1/setup/complete", body);
        var json = await ReadJsonAsync(response);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"Setup failed: {response.StatusCode} {json}");
        BranchId = json.GetProperty("defaultBranchId").GetGuid();
        WarehouseId = json.GetProperty("defaultWarehouseId").GetGuid();
    }

    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body = null,
        bool authenticate = true, string? reauthToken = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
            request.Content = JsonContent.Create(body, options: JsonOptions);
        if (authenticate && AccessToken.Length > 0)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", AccessToken);
        request.Headers.TryAddWithoutValidation("X-Device-Id", DeviceId.ToString());
        if (reauthToken is not null)
            request.Headers.TryAddWithoutValidation("X-Reauth-Token", reauthToken);
        return await Http.SendAsync(request);
    }

    public async Task<HttpResponseMessage> SendWithAccessTokenAsync(HttpMethod method, string path, string accessToken, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null) request.Content = JsonContent.Create(body, options: JsonOptions);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.TryAddWithoutValidation("X-Device-Id", DeviceId.ToString());
        return await Http.SendAsync(request);
    }

    public void AttachBranch(Guid branchId, Guid? warehouseId = null)
    {
        BranchId = branchId;
        if (warehouseId.HasValue) WarehouseId = warehouseId;
    }

    public async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        if (string.IsNullOrWhiteSpace(text)) return default;
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }

    public async Task<JsonElement> GetJsonAsync(string path)
    {
        var response = await SendAsync(HttpMethod.Get, path);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"GET {path} failed: {response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return await ReadJsonAsync(response);
    }

    public async Task<JsonElement> PostJsonAsync(string path, object body, string? reauthToken = null)
    {
        var response = await SendAsync(HttpMethod.Post, path, body, reauthToken: reauthToken);
        var text = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"POST {path} failed: {response.StatusCode} {text}");
        return string.IsNullOrWhiteSpace(text) ? default : await ReadJsonAsync(response);
    }

    public async Task<JsonElement> PutJsonAsync(string path, object body)
    {
        var response = await SendAsync(HttpMethod.Put, path, body);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"PUT {path} failed: {response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return await ReadJsonAsync(response);
    }

    public async Task<Guid> CreateProductAsync(string sku, string name, decimal salePrice = 113m, decimal vatRate = 13m, decimal purchasePrice = 80m)
    {
        var response = await SendAsync(HttpMethod.Post, "/api/v1/products", new
        {
            sku,
            name,
            barcode = (string?)null,
            categoryId = (Guid?)null,
            unitName = "pcs",
            salePrice,
            purchasePrice,
            vatRate,
            isActive = true,
            trackStock = true
        });
        var json = await ReadJsonAsync(response);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"Create product failed: {response.StatusCode} {json}");
        return json.GetProperty("id").GetGuid();
    }

    public async Task StockInAsync(Guid productId, decimal quantity, decimal unitCost = 50m, string? idempotencyKey = null)
    {
        var body = new
        {
            branchId = BranchId,
            series = "PB",
            supplierInvoiceNumber = "SUP-" + Guid.NewGuid().ToString("N")[..8],
            occurredAtUtc = (DateTimeOffset?)null,
            warehouseId = WarehouseId,
            lines = new[]
            {
                new { productId, description = "Stock in", quantity, unitCost, vatRate = 0m, discountAmount = 0m }
            },
            payments = new[] { new { method = "cash", amount = quantity * unitCost, reference = (string?)null } },
            notes = (string?)null,
            idempotencyKey = idempotencyKey ?? Guid.NewGuid().ToString("N")
        };
        await PostJsonAsync("/api/v1/purchase-bills", body);
    }

    public object InvoiceBody(Guid productId, decimal quantity = 1m, decimal unitPrice = 113m, decimal vatRate = 13m,
        decimal payAmount = 113m, string? idempotencyKey = null, DateTimeOffset? occurredAtUtc = null,
        string source = "online", string? documentNumber = null, decimal? discountAmount = null,
        Guid? numberBlockId = null, bool priceOverrideAuthorized = false, bool allowOversell = false,
        bool preferInclusivePricing = true, string? series = null)
    {
        return new
        {
            branchId = BranchId,
            series,
            documentNumber,
            occurredAtUtc,
            customerId = (Guid?)null,
            warehouseId = WarehouseId,
            lines = new[]
            {
                new
                {
                    productId = (Guid?)productId,
                    description = "Line item",
                    quantity,
                    unitPrice,
                    discountAmount = discountAmount ?? 0m,
                    vatRate,
                    unitName = (string?)null,
                    sku = (string?)null
                }
            },
            payments = payAmount <= 0m ? Array.Empty<object>() : new object[]
            {
                new { method = "cash", amount = payAmount, reference = (string?)null }
            },
            notes = (string?)null,
            idempotencyKey = idempotencyKey ?? Guid.NewGuid().ToString("N"),
            source,
            deviceId = (Guid?)DeviceId,
            allowOversell,
            preferInclusivePricing,
            numberBlockId,
            priceOverrideAuthorized
        };
    }

    public async Task<JsonElement> PostInvoiceAsync(object body)
    {
        var response = await SendAsync(HttpMethod.Post, "/api/v1/invoices", body);
        var json = await ReadJsonAsync(response);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"Post invoice failed: {response.StatusCode} {json}");
        return json;
    }

    public void Dispose() => Http.Dispose();
}
