using System.Net;
using System.Text.Json;

namespace Ims.IntegrationTests;

[Collection("Database")]
public sealed class OfflineSyncTests
{
    private readonly TestDatabaseFixture _fixture;

    public OfflineSyncTests(TestDatabaseFixture fixture) => _fixture = fixture;

    private static string Slug(string prefix) => prefix + "-" + Guid.NewGuid().ToString("N")[..10];

    private static async Task<JsonElement> PushAsync(TestApi api, params object[] items)
    {
        var response = await api.SendAsync(HttpMethod.Post, "/api/v1/sync/push", new { deviceId = api.DeviceId, items });
        var json = await api.ReadJsonAsync(response);
        Assert.True(response.IsSuccessStatusCode, response.StatusCode + " " + json);
        return json;
    }

    private static object OfflineItem(string idempotencyKey, TestApi api, object invoice) =>
        new { idempotencyKey, invoice };

    [Fact]
    public async Task OfflinePush_UsesReservedNumbers_FlagsOversell_AndKeepsFailuresRetryable()
    {
        using var api = await TestApi.CreateReadyOrgAsync(_fixture, Slug("sync"), allowNegativeStock: false);
        var productId = await api.CreateProductAsync("SYNC-1", "Sync product", salePrice: 113m);
        await api.StockInAsync(productId, 1m);

        var blockResponse = await api.SendAsync(HttpMethod.Post, "/api/v1/sync/number-blocks", new
        {
            branchId = api.BranchId,
            series = "INV",
            count = 3,
            ttlHours = 24
        });
        var blockJson = await api.ReadJsonAsync(blockResponse);
        Assert.True(blockResponse.IsSuccessStatusCode, blockJson.ToString());
        var blockId = blockJson.GetProperty("blockId").GetGuid();
        var numbers = blockJson.GetProperty("numbers").EnumerateArray().Select(e => e.GetString()!).ToList();
        Assert.Equal(3, numbers.Count);
        Assert.Matches("^INV-\\d{4}-\\d{3}-000001$", numbers[0]);
        Assert.Equal(1, blockJson.GetProperty("startSequence").GetInt64());
        Assert.Equal(3, blockJson.GetProperty("endSequence").GetInt64());
        var fiscalYear = blockJson.GetProperty("fiscalYear").GetString()!;

        var occurredAt = DateTimeOffset.UtcNow.AddMinutes(-30);
        var key1 = "offline-" + Guid.NewGuid().ToString("N");
        var key2 = "offline-" + Guid.NewGuid().ToString("N");
        var key3 = "offline-" + Guid.NewGuid().ToString("N");
        var firstInvoice = api.InvoiceBody(productId, quantity: 1m, unitPrice: 113m, payAmount: 113m,
            idempotencyKey: key1, occurredAtUtc: occurredAt, source: "offline", documentNumber: numbers[0], numberBlockId: blockId);
        var oversellInvoice = api.InvoiceBody(productId, quantity: 5m, unitPrice: 113m, payAmount: 565m,
            idempotencyKey: key2, occurredAtUtc: occurredAt, source: "offline", documentNumber: numbers[1], numberBlockId: blockId);
        var badInvoice = api.InvoiceBody(productId, quantity: 1m, unitPrice: 113m, payAmount: 113m,
            idempotencyKey: key3, occurredAtUtc: occurredAt, source: "offline",
            documentNumber: $"INV-{fiscalYear.Replace('/', '-')}-000099", numberBlockId: blockId);

        var pushed = await PushAsync(api,
            OfflineItem(key1, api, firstInvoice),
            OfflineItem(key2, api, oversellInvoice),
            OfflineItem(key3, api, badInvoice));

        Assert.Equal(2, pushed.GetProperty("acceptedCount").GetInt32());
        Assert.Equal(0, pushed.GetProperty("replayedCount").GetInt32());
        Assert.Equal(1, pushed.GetProperty("failedCount").GetInt32());

        var results = pushed.GetProperty("results");
        Assert.Equal("accepted", results[0].GetProperty("status").GetString());
        Assert.Equal(numbers[0], results[0].GetProperty("documentNumber").GetString());
        Assert.False(results[0].GetProperty("flaggedForReview").GetBoolean());

        Assert.Equal("accepted", results[1].GetProperty("status").GetString());
        Assert.Equal(numbers[1], results[1].GetProperty("documentNumber").GetString());
        Assert.True(results[1].GetProperty("flaggedForReview").GetBoolean());
        var reasons = results[1].GetProperty("reviewReasons").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.Contains("oversell", reasons);

        Assert.Equal("failed", results[2].GetProperty("status").GetString());
        Assert.Equal("invalid_document_number", results[2].GetProperty("errorCode").GetString());

        // Original device timestamp and offline source are preserved; stock went negative and is flagged.
        var invoiceId = results[0].GetProperty("invoiceId").GetGuid();
        var detail = await api.GetJsonAsync($"/api/v1/invoices/{invoiceId}");
        Assert.Equal("offline", detail.GetProperty("source").GetString());
        Assert.Equal(numbers[0], detail.GetProperty("documentNumber").GetString());
        Assert.Equal(occurredAt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm"), detail.GetProperty("occurredAtUtc").GetDateTimeOffset().ToUniversalTime().ToString("yyyy-MM-ddTHH:mm"));
        Assert.Equal(-5m, await _fixture.ScalarOwnerAsync<decimal>(
            "SELECT quantity FROM inventory.stock_balances WHERE org_id = @org AND product_id = @product",
            ("org", api.OrgId), ("product", productId)));
        var flaggedInvoices = await api.GetJsonAsync("/api/v1/invoices?flaggedOnly=true&pageSize=10");
        Assert.Equal(1, flaggedInvoices.GetProperty("items").GetArrayLength());
        Assert.Equal(numbers[1], flaggedInvoices.GetProperty("items")[0].GetProperty("documentNumber").GetString());

        // Replaying an accepted offline item returns "replayed" and does not create a duplicate.
        var replay = await PushAsync(api, OfflineItem(key1, api, firstInvoice));
        Assert.Equal(1, replay.GetProperty("replayedCount").GetInt32());
        Assert.True(replay.GetProperty("results")[0].GetProperty("alreadyExisted").GetBoolean());
        Assert.Equal(invoiceId, replay.GetProperty("results")[0].GetProperty("invoiceId").GetGuid());
        Assert.Equal(2, await _fixture.ScalarOwnerAsync<long>(
            "SELECT count(*) FROM sales.invoices WHERE org_id = @org", ("org", api.OrgId)));

        // Failed item is persisted in the visible failed queue with its payload.
        var failures = await api.GetJsonAsync("/api/v1/sync/failures");
        Assert.Equal(1, failures.GetProperty("totalCount").GetInt32());
        var failed = failures.GetProperty("items")[0];
        Assert.Equal(key3, failed.GetProperty("idempotencyKey").GetString());
        Assert.Equal("invalid_document_number", failed.GetProperty("errorCode").GetString());
        Assert.Equal("failed", failed.GetProperty("status").GetString());
        Assert.Equal(1, failed.GetProperty("attempts").GetInt32());
        Assert.Contains(key3, failed.GetProperty("payloadJson").GetString());
        var failedId = failed.GetProperty("id").GetGuid();

        // Retrying with the corrected reserved number posts the sale and resolves the failed row.
        var correctedInvoice = api.InvoiceBody(productId, quantity: 1m, unitPrice: 113m, payAmount: 113m,
            idempotencyKey: key3, occurredAtUtc: occurredAt, source: "offline", documentNumber: numbers[2], numberBlockId: blockId);
        var retryResponse = await api.SendAsync(HttpMethod.Post, $"/api/v1/sync/failures/{failedId}/retry",
            OfflineItem(key3, api, correctedInvoice));
        var retryJson = await api.ReadJsonAsync(retryResponse);
        Assert.True(retryResponse.IsSuccessStatusCode, retryJson.ToString());
        Assert.Equal("accepted", retryJson.GetProperty("status").GetString());
        Assert.Equal(numbers[2], retryJson.GetProperty("documentNumber").GetString());

        var openFailures = await api.GetJsonAsync("/api/v1/sync/failures");
        Assert.Equal(0, openFailures.GetProperty("totalCount").GetInt32());
        var resolvedFailures = await api.GetJsonAsync("/api/v1/sync/failures?includeResolved=true");
        Assert.Equal(1, resolvedFailures.GetProperty("totalCount").GetInt32());
        Assert.Equal("resolved", resolvedFailures.GetProperty("items")[0].GetProperty("status").GetString());
        Assert.Equal(2, resolvedFailures.GetProperty("items")[0].GetProperty("attempts").GetInt32());

        // The document number chain is valid across all three offline invoices.
        var chain = await api.GetJsonAsync($"/api/v1/invoice-chains/verify?branchId={api.BranchId}&series=INV&fiscalYear={Uri.EscapeDataString(fiscalYear)}");
        Assert.True(chain.GetProperty("isValid").GetBoolean());
        Assert.Equal(3, chain.GetProperty("checkedCount").GetInt32());
        Assert.Equal(3, await _fixture.ScalarOwnerAsync<long>(
            "SELECT last_chain_sequence FROM sales.invoice_chain_heads WHERE org_id = @org AND series = 'INV'", ("org", api.OrgId)));
    }

    [Fact]
    public async Task ExpiredOfflineBlocks_RecordCancelledNumbers_AndNeverReuseThem()
    {
        using var api = await TestApi.CreateReadyOrgAsync(_fixture, Slug("blocks"), allowNegativeStock: true);
        var productId = await api.CreateProductAsync("BLOCK-1", "Block product");
        await api.StockInAsync(productId, 10m);

        var blockResponse = await api.SendAsync(HttpMethod.Post, "/api/v1/sync/number-blocks", new
        {
            branchId = api.BranchId,
            series = "INV",
            count = 2,
            ttlHours = 1
        });
        var block = await api.ReadJsonAsync(blockResponse);
        Assert.True(blockResponse.IsSuccessStatusCode, block.ToString());
        var blockId = block.GetProperty("blockId").GetGuid();
        var numbers = block.GetProperty("numbers").EnumerateArray().Select(e => e.GetString()!).ToList();
        var fiscalYear = block.GetProperty("fiscalYear").GetString()!;
        var occurredAt = DateTimeOffset.UtcNow.AddMinutes(-10);

        // Use the first number before the block expires.
        var key1 = "block-use-" + Guid.NewGuid().ToString("N");
        var pushed = await PushAsync(api,
            OfflineItem(key1, api, api.InvoiceBody(productId, quantity: 1m, unitPrice: 113m, payAmount: 113m,
                idempotencyKey: key1, occurredAtUtc: occurredAt, source: "offline", documentNumber: numbers[0], numberBlockId: blockId)));
        Assert.Equal(1, pushed.GetProperty("acceptedCount").GetInt32());

        // Expire the block and let the job record unused numbers as cancelled.
        await _fixture.ExecuteOwnerAsync(
            "UPDATE sales.offline_number_blocks SET expires_at_utc = now() - interval '1 hour' WHERE id = @id", ("id", blockId));
        var cancel = await api.SendAsync(HttpMethod.Post, "/api/v1/sync/number-blocks/cancel-expired");
        Assert.Equal(HttpStatusCode.NoContent, cancel.StatusCode);

        Assert.Equal("expired", await _fixture.ScalarOwnerAsync<string>(
            "SELECT status FROM sales.offline_number_blocks WHERE id = @id", ("id", blockId)));
        Assert.Equal(1, await _fixture.ScalarOwnerAsync<long>(
            "SELECT count(*) FROM sales.offline_number_cancellations WHERE org_id = @org AND block_id = @id AND sequence = 2 AND reason = 'block_expired'",
            ("org", api.OrgId), ("id", blockId)));
        Assert.Equal(0, await _fixture.ScalarOwnerAsync<long>(
            "SELECT count(*) FROM sales.offline_number_cancellations WHERE org_id = @org AND block_id = @id AND sequence = 1",
            ("org", api.OrgId), ("id", blockId)));

        // Pushing the cancelled number fails even though the block row still spans it.
        var key2 = "block-cancelled-" + Guid.NewGuid().ToString("N");
        var rejected = await PushAsync(api,
            OfflineItem(key2, api, api.InvoiceBody(productId, quantity: 1m, unitPrice: 113m, payAmount: 113m,
                idempotencyKey: key2, occurredAtUtc: occurredAt, source: "offline", documentNumber: numbers[1], numberBlockId: blockId)));
        Assert.Equal(1, rejected.GetProperty("failedCount").GetInt32());
        Assert.Equal("invalid_document_number", rejected.GetProperty("results")[0].GetProperty("errorCode").GetString());

        // A new block starts after the cancelled range; cancelled numbers are never reused.
        var secondBlockResponse = await api.SendAsync(HttpMethod.Post, "/api/v1/sync/number-blocks", new
        {
            branchId = api.BranchId,
            series = "INV",
            count = 1,
            ttlHours = 1
        });
        var secondBlock = await api.ReadJsonAsync(secondBlockResponse);
        Assert.True(secondBlockResponse.IsSuccessStatusCode, secondBlock.ToString());
        Assert.Equal(3, secondBlock.GetProperty("startSequence").GetInt64());
        Assert.Equal($"INV-{fiscalYear.Replace('/', '-')}-000003", secondBlock.GetProperty("numbers")[0].GetString());
    }

    [Fact]
    public async Task SyncPull_PaginatesChanges_AndIncludesTombstones()
    {
        using var api = await TestApi.CreateReadyOrgAsync(_fixture, Slug("pull"));
        var productA = await api.CreateProductAsync("PULL-A", "Pull A");
        var productB = await api.CreateProductAsync("PULL-B", "Pull B");

        var seenProductIds = new HashSet<Guid>();
        string? cursor = null;
        var pages = 0;
        var sawMore = false;
        do
        {
            var response = await api.SendAsync(HttpMethod.Post, "/api/v1/sync/pull", new { cursor, limit = 1 });
            var json = await api.ReadJsonAsync(response);
            Assert.True(response.IsSuccessStatusCode, json.ToString());
            Assert.True(json.GetProperty("store").GetProperty("setupComplete").GetBoolean());
            Assert.Equal("Test Store", json.GetProperty("store").GetProperty("identity").GetProperty("displayName").GetString());

            var productCount = 0;
            foreach (var p in json.GetProperty("products").EnumerateArray())
            {
                seenProductIds.Add(p.GetProperty("id").GetGuid());
                productCount++;
            }
            var categoryCount = json.GetProperty("categories").GetArrayLength();
            var warehouseCount = json.GetProperty("warehouses").GetArrayLength();
            Assert.True(productCount + categoryCount + warehouseCount <= 1, "limit=1 should return at most one changed entity per page");
            sawMore |= json.GetProperty("hasMore").GetBoolean();
            cursor = json.GetProperty("nextCursor").ValueKind == JsonValueKind.Null ? null : json.GetProperty("nextCursor").GetString();
            pages++;
            Assert.True(pages < 50, "Pagination did not terminate");
        } while (cursor is not null);
        Assert.True(sawMore);
        Assert.Contains(productA, seenProductIds);
        Assert.Contains(productB, seenProductIds);

        // Invalid cursor is a validation error.
        var badCursor = await api.SendAsync(HttpMethod.Post, "/api/v1/sync/pull", new { cursor = "not-a-cursor", limit = 10 });
        Assert.Equal(HttpStatusCode.BadRequest, badCursor.StatusCode);
        Assert.Equal("validation_failed", (await api.ReadJsonAsync(badCursor)).GetProperty("code").GetString());

        // Deleting a product produces a tombstone in the incremental pull.
        var since = DateTimeOffset.UtcNow.AddSeconds(-1);
        var delete = await api.SendAsync(HttpMethod.Delete, $"/api/v1/products/{productA}");
        Assert.True(delete.IsSuccessStatusCode);
        var incremental = await api.PostJsonAsync("/api/v1/sync/pull", new { sinceUtc = since, limit = 200 });
        var tombstone = incremental.GetProperty("products").EnumerateArray().Single(p => p.GetProperty("id").GetGuid() == productA);
        Assert.True(tombstone.GetProperty("isDeleted").GetBoolean());
        Assert.False(tombstone.GetProperty("isActive").GetBoolean());
        Assert.DoesNotContain(productB, incremental.GetProperty("products").EnumerateArray().Where(p => p.GetProperty("isDeleted").GetBoolean()).Select(p => p.GetProperty("id").GetGuid()));
    }
}
