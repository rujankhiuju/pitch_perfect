using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Ims.Shared.Security;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Ims.IntegrationTests;

[Collection("Database")]
public sealed class AuthAndSetupTests
{
    private readonly TestDatabaseFixture _fixture;

    public AuthAndSetupTests(TestDatabaseFixture fixture) => _fixture = fixture;

    private static string Slug(string prefix) => prefix + "-" + Guid.NewGuid().ToString("N")[..10];

    [Fact]
    public async Task Login_ReportsSetupRequired_RefreshesWithRotation_AndReuseRevokesFamily()
    {
        var slug = Slug("auth");
        await _fixture.CreateOrganizationAsync(slug);
        var api = await TestApi.LoginAsync(_fixture, slug);
        var login = await api.PostJsonAsync("/api/v1/auth/login", new { organizationSlug = slug, email = api.Email, password = api.Password });
        Assert.True(login.GetProperty("setupRequired").GetBoolean());
        Assert.Equal(Permissions.RoleAdmin, login.GetProperty("user").GetProperty("role").GetString());
        Assert.False(login.GetProperty("store").GetProperty("setupComplete").GetBoolean());

        var me = await api.GetJsonAsync("/api/v1/auth/me");
        Assert.True(me.GetProperty("setupRequired").GetBoolean());
        Assert.False(me.GetProperty("store").GetProperty("setupComplete").GetBoolean());
        Assert.Equal(Permissions.All.Count, me.GetProperty("user").GetProperty("permissions").GetArrayLength());

        // Wrong password is an RFC 7807 401.
        var wrong = await api.SendAsync(HttpMethod.Post, "/api/v1/auth/login",
            new { organizationSlug = slug, email = api.Email, password = "DefinitelyWrong!1" }, authenticate: false);
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Equal("application/problem+json", wrong.Content.Headers.ContentType?.MediaType);
        var wrongJson = await api.ReadJsonAsync(wrong);
        Assert.Equal(401, wrongJson.GetProperty("status").GetInt32());
        Assert.Equal("invalid_credentials", wrongJson.GetProperty("code").GetString());
        Assert.Equal("/api/v1/auth/login", wrongJson.GetProperty("instance").GetString());
        Assert.False(string.IsNullOrWhiteSpace(wrongJson.GetProperty("title").GetString()));

        // Refresh rotates the token; the old token is now replaced.
        var firstRefreshToken = api.RefreshToken;
        var refreshResponse = await api.SendAsync(HttpMethod.Post, "/api/v1/auth/refresh",
            new { refreshToken = firstRefreshToken }, authenticate: false);
        var refreshJson = await api.ReadJsonAsync(refreshResponse);
        Assert.True(refreshResponse.IsSuccessStatusCode, refreshJson.ToString());
        var secondRefreshToken = refreshJson.GetProperty("refreshToken").GetString()!;
        Assert.NotEqual(firstRefreshToken, secondRefreshToken);
        Assert.False(string.IsNullOrWhiteSpace(refreshJson.GetProperty("accessToken").GetString()));
        Assert.True(refreshJson.GetProperty("setupRequired").GetBoolean());

        // Reusing the replaced token is detected, returns 401 refresh_token_reused, and revokes the whole family.
        var reuse = await api.SendAsync(HttpMethod.Post, "/api/v1/auth/refresh",
            new { refreshToken = firstRefreshToken }, authenticate: false);
        Assert.Equal(HttpStatusCode.Unauthorized, reuse.StatusCode);
        var reuseJson = await api.ReadJsonAsync(reuse);
        Assert.Equal("refresh_token_reused", reuseJson.GetProperty("code").GetString());

        var afterFamilyRevoke = await api.SendAsync(HttpMethod.Post, "/api/v1/auth/refresh",
            new { refreshToken = secondRefreshToken }, authenticate: false);
        Assert.Equal(HttpStatusCode.Unauthorized, afterFamilyRevoke.StatusCode);
        Assert.Equal("invalid_refresh_token", (await api.ReadJsonAsync(afterFamilyRevoke)).GetProperty("code").GetString());

        // Refresh tokens are stored hashed, never in plaintext.
        var storedRawTokens = await _fixture.ScalarOwnerAsync<long>(
            "SELECT count(*) FROM identity.refresh_tokens WHERE org_id = @org AND token_hash IN (@t1, @t2)",
            ("org", api.OrgId), ("t1", firstRefreshToken), ("t2", secondRefreshToken));
        Assert.Equal(0, storedRawTokens);
        Assert.True(await _fixture.ScalarOwnerAsync<long>(
            "SELECT count(*) FROM identity.refresh_tokens WHERE org_id = @org", ("org", api.OrgId)) >= 2);

        // Logout revokes the presented refresh token.
        var api2 = await TestApi.LoginAsync(_fixture, slug);
        var logout = await api2.SendAsync(HttpMethod.Post, "/api/v1/auth/logout",
            new { refreshToken = api2.RefreshToken }, authenticate: false);
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        var refreshAfterLogout = await api2.SendAsync(HttpMethod.Post, "/api/v1/auth/refresh",
            new { refreshToken = api2.RefreshToken }, authenticate: false);
        Assert.Equal(HttpStatusCode.Unauthorized, refreshAfterLogout.StatusCode);
    }

    [Fact]
    public async Task ManagerReauth_IsRequiredForSensitiveActions_AndReauthTokenCannotAuthenticateApi()
    {
        var slug = Slug("reauth");
        using var admin = await TestApi.CreateReadyOrgAsync(_fixture, slug, allowNegativeStock: true);
        var productId = await admin.CreateProductAsync("REAUTH-1", "Reauth product");
        await admin.StockInAsync(productId, 10m);

        // Wrong PIN rejected.
        var badPin = await admin.SendAsync(HttpMethod.Post, "/api/v1/auth/verify-pin", new { pin = "0000" });
        Assert.Equal(HttpStatusCode.Forbidden, badPin.StatusCode);
        Assert.Equal("invalid_pin", (await admin.ReadJsonAsync(badPin)).GetProperty("code").GetString());

        var pinResponse = await admin.PostJsonAsync("/api/v1/auth/verify-pin", new { pin = "2468" });
        var reauthToken = pinResponse.GetProperty("reauthToken").GetString()!;
        Assert.True(pinResponse.GetProperty("expiresInSeconds").GetInt32() > 0);

        // A re-auth token is not an access token.
        var meWithReauth = await admin.SendWithAccessTokenAsync(HttpMethod.Get, "/api/v1/auth/me", reauthToken);
        Assert.Equal(HttpStatusCode.Unauthorized, meWithReauth.StatusCode);
        var meWithReauthJson = await admin.ReadJsonAsync(meWithReauth);
        Assert.Equal("unauthenticated", meWithReauthJson.GetProperty("code").GetString());

        // Stock adjustment requires manager re-auth and is audited.
        var adjustmentBody = new
        {
            warehouseId = admin.WarehouseId,
            reason = "Cycle count correction",
            notes = "Test adjustment",
            lines = new[] { new { productId, quantityChange = -2m, unitCost = 50m } }
        };
        var noReauth = await admin.SendAsync(HttpMethod.Post, "/api/v1/stock/adjustments", adjustmentBody);
        Assert.Equal(HttpStatusCode.Forbidden, noReauth.StatusCode);
        Assert.Equal("reauth_required", (await admin.ReadJsonAsync(noReauth)).GetProperty("code").GetString());

        var adjusted = await admin.SendAsync(HttpMethod.Post, "/api/v1/stock/adjustments", adjustmentBody, reauthToken: reauthToken);
        var adjustedJson = await admin.ReadJsonAsync(adjusted);
        Assert.True(adjusted.IsSuccessStatusCode, adjustedJson.ToString());
        Assert.Equal(8m, await _fixture.ScalarOwnerAsync<decimal>(
            "SELECT quantity FROM inventory.stock_balances WHERE org_id = @org AND product_id = @product",
            ("org", admin.OrgId), ("product", productId)));
        Assert.True(await _fixture.ScalarOwnerAsync<long>(
            "SELECT count(*) FROM shared.audit_log WHERE org_id = @org AND action = 'reauth.stock_adjustment' AND user_id IS NOT NULL",
            ("org", admin.OrgId)) >= 1);
        Assert.True(await _fixture.ScalarOwnerAsync<long>(
            "SELECT count(*) FROM shared.audit_log WHERE org_id = @org AND entity_type = 'StockAdjustment' AND action = 'create'",
            ("org", admin.OrgId)) >= 1);

        // Price override requires manager re-auth as well; authorized override posts with a review flag.
        var overrideBody = admin.InvoiceBody(productId, quantity: 1m, unitPrice: 90m, payAmount: 90m,
            idempotencyKey: "override-" + Guid.NewGuid().ToString("N"), priceOverrideAuthorized: true);
        var overrideNoReauth = await admin.SendAsync(HttpMethod.Post, "/api/v1/invoices", overrideBody);
        Assert.Equal(HttpStatusCode.Forbidden, overrideNoReauth.StatusCode);
        Assert.Equal("reauth_required", (await admin.ReadJsonAsync(overrideNoReauth)).GetProperty("code").GetString());

        var overrideResponse = await admin.SendAsync(HttpMethod.Post, "/api/v1/invoices", overrideBody, reauthToken: reauthToken);
        var overrideJson = await admin.ReadJsonAsync(overrideResponse);
        Assert.True(overrideResponse.IsSuccessStatusCode, overrideJson.ToString());
        Assert.True(overrideJson.GetProperty("flaggedForReview").GetBoolean());
        Assert.Contains("price_override", overrideJson.GetProperty("reviewReasons").EnumerateArray().Select(e => e.GetString()));

        // Void and refund require re-auth too.
        var voidNoReauth = await admin.SendAsync(HttpMethod.Post, $"/api/v1/invoices/{overrideJson.GetProperty("invoiceId").GetGuid()}/void",
            new { reason = "test" });
        Assert.Equal(HttpStatusCode.Forbidden, voidNoReauth.StatusCode);
        Assert.Equal("reauth_required", (await admin.ReadJsonAsync(voidNoReauth)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task SetupWizard_SettingsUpdateAudited_SnapshotReceipts_AndCashierRestrictions()
    {
        var slug = Slug("setup");
        await _fixture.CreateOrganizationAsync(slug);
        using var admin = await TestApi.LoginAsync(_fixture, slug);
        var productId = await admin.CreateProductAsync("SETUP-1", "Setup product");

        // Posting before setup fails with a clear domain error.
        var preSetupInvoice = await admin.SendAsync(HttpMethod.Post, "/api/v1/invoices",
            admin.InvoiceBody(productId, idempotencyKey: "presetup-" + Guid.NewGuid().ToString("N")));
        Assert.Equal((HttpStatusCode)422, preSetupInvoice.StatusCode);
        var preSetupJson = await admin.ReadJsonAsync(preSetupInvoice);
        Assert.Equal("missing_business_identity", preSetupJson.GetProperty("code").GetString());

        // Validation: VAT registered requires a VAT number.
        var invalidSetup = await admin.SendAsync(HttpMethod.Post, "/api/v1/setup/complete", new
        {
            identity = new
            {
                displayName = "Old Store",
                legalName = "Old Store Pvt Ltd",
                pan = "123456789",
                vatRegistered = true,
                vatNumber = "",
                address = "Kathmandu",
                phone = "9800000000",
                email = "store@example.test",
                invoiceHeaderNote = "Thanks",
                logoUrl = (string?)null
            },
            preferences = new
            {
                businessType = "retail",
                pricesVatInclusive = true,
                defaultVatRate = 13m,
                enabledPaymentMethods = new[] { "cash" },
                receiptWidthMm = 80,
                defaultInvoiceSeries = "INV",
                allowNegativeStock = true
            },
            defaults = new { branchName = "Main", branchCode = "MAIN", warehouseName = "Store", allowNegativeStock = true }
        });
        Assert.Equal(HttpStatusCode.BadRequest, invalidSetup.StatusCode);
        Assert.Equal("validation_failed", (await admin.ReadJsonAsync(invalidSetup)).GetProperty("code").GetString());

        await admin.CompleteSetupAsync(pricesVatInclusive: true, allowNegativeStock: true, displayName: "Old Store", receiptWidthMm: 80);

        // Setup cannot run twice.
        var secondSetup = await admin.SendAsync(HttpMethod.Post, "/api/v1/setup/complete", new
        {
            identity = new { displayName = "X", legalName = "X", vatRegistered = false, address = "A", phone = "1" },
            preferences = new
            {
                businessType = "retail", pricesVatInclusive = true, defaultVatRate = 13m,
                enabledPaymentMethods = new[] { "cash" }, receiptWidthMm = 80, defaultInvoiceSeries = "INV",
                allowNegativeStock = false
            },
            defaults = new { branchName = "Main", branchCode = "MAIN", warehouseName = "Store", allowNegativeStock = false }
        });
        Assert.Equal(HttpStatusCode.Conflict, secondSetup.StatusCode);
        Assert.Equal("setup_already_complete", (await admin.ReadJsonAsync(secondSetup)).GetProperty("code").GetString());

        // Fresh login now reports setupComplete and /me too.
        using (var relogin = await TestApi.LoginAsync(_fixture, slug))
        {
            var login = await relogin.PostJsonAsync("/api/v1/auth/login", new { organizationSlug = slug, email = relogin.Email, password = relogin.Password });
            Assert.False(login.GetProperty("setupRequired").GetBoolean());
            Assert.True(login.GetProperty("store").GetProperty("setupComplete").GetBoolean());
            Assert.Equal("Old Store", login.GetProperty("store").GetProperty("identity").GetProperty("displayName").GetString());
            var me = await relogin.GetJsonAsync("/api/v1/auth/me");
            Assert.False(me.GetProperty("setupRequired").GetBoolean());
            Assert.True(login.GetProperty("store").GetProperty("defaultBranchId").GetGuid() == admin.BranchId);
            Assert.Equal("MAIN", login.GetProperty("store").GetProperty("defaultBranchCode").GetString());
        }

        // Old receipt shows the snapshot identity from posting time and the live receipt width preference.
        await admin.StockInAsync(productId, 10m);
        var oldInvoice = await admin.PostInvoiceAsync(admin.InvoiceBody(productId,
            idempotencyKey: "snap-old-" + Guid.NewGuid().ToString("N")));
        var oldInvoiceId = oldInvoice.GetProperty("invoiceId").GetGuid();

        // Settings update is admin-only, audited, and applies immediately to new receipts.
        var newIdentity = new
        {
            displayName = "New Store",
            legalName = "New Store Pvt Ltd",
            pan = "987654321",
            vatRegistered = true,
            vatNumber = "987654321",
            address = "Lalitpur, Nepal",
            phone = "9811111111",
            email = "new@example.test",
            invoiceHeaderNote = "Welcome",
            logoUrl = (string?)null
        };
        var newPreferences = new
        {
            businessType = "grocery",
            pricesVatInclusive = true,
            defaultVatRate = 13m,
            enabledPaymentMethods = new[] { "cash", "card", "qr" },
            receiptWidthMm = 58,
            defaultInvoiceSeries = "INV",
            allowNegativeStock = true
        };
        var updated = await admin.PutJsonAsync("/api/v1/settings", new { identity = newIdentity, preferences = newPreferences });
        Assert.Equal("New Store", updated.GetProperty("identity").GetProperty("displayName").GetString());
        Assert.Equal(58, updated.GetProperty("preferences").GetProperty("receiptWidthMm").GetInt32());

        var auditUpdates = await _fixture.ScalarOwnerAsync<long>(
            "SELECT count(*) FROM shared.audit_log WHERE org_id = @org AND action = 'update' AND entity_type IN ('Organization','StoreSettings') AND user_id IS NOT NULL",
            ("org", admin.OrgId));
        Assert.True(auditUpdates >= 2, $"Expected Organization and StoreSettings audit updates, got {auditUpdates}");

        var oldReceipt = await admin.GetJsonAsync($"/api/v1/invoices/{oldInvoiceId}/receipt");
        Assert.True(oldReceipt.GetProperty("identityIsSnapshot").GetBoolean());
        Assert.Equal("Old Store", oldReceipt.GetProperty("store").GetProperty("displayName").GetString());
        Assert.Equal(58, oldReceipt.GetProperty("receiptWidthMm").GetInt32());

        var newInvoice = await admin.PostInvoiceAsync(admin.InvoiceBody(productId,
            idempotencyKey: "snap-new-" + Guid.NewGuid().ToString("N")));
        var newReceipt = await admin.GetJsonAsync($"/api/v1/invoices/{newInvoice.GetProperty("invoiceId").GetGuid()}/receipt");
        Assert.True(newReceipt.GetProperty("identityIsSnapshot").GetBoolean());
        Assert.Equal("New Store", newReceipt.GetProperty("store").GetProperty("displayName").GetString());
        Assert.Equal(58, newReceipt.GetProperty("receiptWidthMm").GetInt32());

        // Cashier account: can sell, but cannot change settings, configure CBMS, or call setup.
        var cashierEmail = $"cashier@{slug}.test";
        await _fixture.CreateUserAsync(admin.OrgId, cashierEmail, Permissions.RoleCashier);
        using var cashier = await TestApi.LoginAsync(_fixture, slug, cashierEmail);
        cashier.AttachBranch(admin.BranchId!.Value, admin.WarehouseId);

        var cashierSettingsPut = await cashier.SendAsync(HttpMethod.Put, "/api/v1/settings", new { identity = newIdentity, preferences = newPreferences });
        Assert.Equal(HttpStatusCode.Forbidden, cashierSettingsPut.StatusCode);
        Assert.Equal("forbidden", (await cashier.ReadJsonAsync(cashierSettingsPut)).GetProperty("code").GetString());

        var cashierSetup = await cashier.SendAsync(HttpMethod.Post, "/api/v1/setup/complete", new
        {
            identity = new { displayName = "X", legalName = "X", vatRegistered = false, address = "A", phone = "1" },
            preferences = new
            {
                businessType = "retail", pricesVatInclusive = true, defaultVatRate = 13m,
                enabledPaymentMethods = new[] { "cash" }, receiptWidthMm = 80, defaultInvoiceSeries = "INV",
                allowNegativeStock = false
            },
            defaults = new { branchName = "Main", branchCode = "MAIN", warehouseName = "Store", allowNegativeStock = false }
        });
        Assert.Equal(HttpStatusCode.Forbidden, cashierSetup.StatusCode);
        Assert.Equal("forbidden", (await cashier.ReadJsonAsync(cashierSetup)).GetProperty("code").GetString());

        var cashierCbms = await cashier.SendAsync(HttpMethod.Put, "/api/v1/settings/cbms",
            new { endpointUrl = "https://cbms.example.test", username = "u", password = "p", isEnabled = true });
        Assert.Equal(HttpStatusCode.Forbidden, cashierCbms.StatusCode);

        // Cashier can still sell.
        var cashierSale = await cashier.SendAsync(HttpMethod.Post, "/api/v1/invoices",
            cashier.InvoiceBody(productId, idempotencyKey: "cashier-sale-" + Guid.NewGuid().ToString("N"), series: "POS"));
        var cashierSaleJson = await cashier.ReadJsonAsync(cashierSale);
        Assert.True(cashierSale.IsSuccessStatusCode, cashierSaleJson.ToString());

        // Validation errors are RFC 7807.
        var badSettings = await admin.SendAsync(HttpMethod.Put, "/api/v1/settings", new
        {
            identity = newIdentity,
            preferences = new { businessType = "unknown", pricesVatInclusive = true, defaultVatRate = 13m, enabledPaymentMethods = new[] { "cash" }, receiptWidthMm = 80, defaultInvoiceSeries = "INV", allowNegativeStock = true }
        });
        Assert.Equal(HttpStatusCode.BadRequest, badSettings.StatusCode);
        var badSettingsJson = await admin.ReadJsonAsync(badSettings);
        Assert.Equal("validation_failed", badSettingsJson.GetProperty("code").GetString());
        Assert.True(badSettingsJson.TryGetProperty("detail", out _));
    }

    [Fact]
    public async Task LoginPinAndSyncEndpoints_AreRateLimited_WithRfc7807Responses()
    {
        var slug = Slug("ratelimit");
        using var api = await TestApi.CreateReadyOrgAsync(_fixture, slug);
        var deviceId = api.DeviceId;
        var accessToken = api.AccessToken;

        var names = new[] { "RateLimiting__LoginPermitLimit", "RateLimiting__PinPermitLimit", "RateLimiting__SyncPermitLimit" };
        var previous = names.ToDictionary(n => n, Environment.GetEnvironmentVariable);
        WebApplicationFactory<Program>? factory = null;
        HttpClient? client = null;
        try
        {
            Environment.SetEnvironmentVariable("RateLimiting__LoginPermitLimit", "2");
            Environment.SetEnvironmentVariable("RateLimiting__PinPermitLimit", "1");
            Environment.SetEnvironmentVariable("RateLimiting__SyncPermitLimit", "2");
            factory = _fixture.CreateDerivedFactory(_ => { });
            client = factory.CreateClient();
        }
        finally
        {
            foreach (var kv in previous) Environment.SetEnvironmentVariable(kv.Key, kv.Value);
        }
        using var _client = client;
        using var _factory = factory;

        // Login fixed window: 2 permits, then 429 with RFC 7807.
        for (var i = 0; i < 2; i++)
        {
            var attempt = await client!.PostAsJsonAsync("/api/v1/auth/login",
                new { organizationSlug = slug, email = api.Email, password = "WrongPass!1" });
            Assert.Equal(HttpStatusCode.Unauthorized, attempt.StatusCode);
        }
        var limitedLogin = await client!.PostAsJsonAsync("/api/v1/auth/login",
            new { organizationSlug = slug, email = api.Email, password = api.Password });
        Assert.Equal(HttpStatusCode.TooManyRequests, limitedLogin.StatusCode);
        Assert.Equal("application/problem+json", limitedLogin.Content.Headers.ContentType?.MediaType);
        using (var doc = JsonDocument.Parse(await limitedLogin.Content.ReadAsStringAsync()))
        {
            Assert.Equal(429, doc.RootElement.GetProperty("status").GetInt32());
            Assert.Equal("rate_limited", doc.RootElement.GetProperty("code").GetString());
        }

        // Authenticated requests reuse the JWT from the main host.
        client!.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        client.DefaultRequestHeaders.TryAddWithoutValidation("X-Device-Id", deviceId.ToString());

        // PIN verification: 1 permit, then 429.
        var pin1 = await client.PostAsJsonAsync("/api/v1/auth/verify-pin", new { pin = "0000" });
        Assert.Equal(HttpStatusCode.Forbidden, pin1.StatusCode);
        var pin2 = await client.PostAsJsonAsync("/api/v1/auth/verify-pin", new { pin = "2468" });
        Assert.Equal(HttpStatusCode.TooManyRequests, pin2.StatusCode);
        Assert.Equal("rate_limited", (await pin2.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());

        // Sync endpoints: 2 permits, then 429.
        for (var i = 0; i < 2; i++)
        {
            var pull = await client.PostAsJsonAsync("/api/v1/sync/pull", new { limit = 1 });
            Assert.True(pull.IsSuccessStatusCode, pull.StatusCode.ToString());
        }
        var limitedSync = await client.PostAsJsonAsync("/api/v1/sync/pull", new { limit = 1 });
        Assert.Equal(HttpStatusCode.TooManyRequests, limitedSync.StatusCode);
        Assert.Equal("rate_limited", (await limitedSync.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
    }
}
