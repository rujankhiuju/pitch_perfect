using System.Text.Json;

namespace Ims.IntegrationTests;

[Collection("Database")]
public sealed class PostingAndConcurrencyTests
{
    private readonly TestDatabaseFixture _fixture;

    public PostingAndConcurrencyTests(TestDatabaseFixture fixture) => _fixture = fixture;

    private static string Slug(string prefix) => prefix + "-" + Guid.NewGuid().ToString("N")[..10];

    [Fact]
    public async Task InvoicePosting_IsIdempotent_Audited_Journaled_Outboxed_AndVerifiable()
    {
        using var api = await TestApi.CreateReadyOrgAsync(_fixture, Slug("posting"));
        var productId = await api.CreateProductAsync("POST-1", "Posting product");
        await api.StockInAsync(productId, 20m);
        var idempotencyKey = "idem-" + Guid.NewGuid().ToString("N");
        var body = api.InvoiceBody(productId, quantity: 2m, unitPrice: 113m, payAmount: 226m, idempotencyKey: idempotencyKey);

        var first = await api.PostInvoiceAsync(body);
        var invoiceId = first.GetProperty("invoiceId").GetGuid();
        var documentNumber = first.GetProperty("documentNumber").GetString()!;
        var fiscalYear = first.GetProperty("fiscalYear").GetString()!;
        var invoiceHash = first.GetProperty("invoiceHash").GetString()!;
        Assert.False(first.GetProperty("alreadyExisted").GetBoolean());
        Assert.Matches("^INV-\\d{4}-\\d{3}-\\d{6}$", documentNumber);
        Assert.Matches("^[0-9a-f]{64}$", invoiceHash);
        Assert.Equal(226m, first.GetProperty("totalAmount").GetDecimal());
        Assert.Equal(26m, first.GetProperty("vatAmount").GetDecimal());
        Assert.Equal(200m, first.GetProperty("taxableAmount").GetDecimal());

        var replay = await api.PostInvoiceAsync(body);
        Assert.True(replay.GetProperty("alreadyExisted").GetBoolean());
        Assert.Equal(invoiceId, replay.GetProperty("invoiceId").GetGuid());
        Assert.Equal(documentNumber, replay.GetProperty("documentNumber").GetString());
        Assert.Equal(invoiceHash, replay.GetProperty("invoiceHash").GetString());

        var conflictBody = api.InvoiceBody(productId, quantity: 3m, unitPrice: 113m, payAmount: 339m, idempotencyKey: idempotencyKey);
        var conflict = await api.SendAsync(HttpMethod.Post, "/api/v1/invoices", conflictBody);
        Assert.Equal(System.Net.HttpStatusCode.Conflict, conflict.StatusCode);
        var conflictJson = await api.ReadJsonAsync(conflict);
        Assert.Equal("idempotency_conflict", conflictJson.GetProperty("code").GetString());

        // Exactly one invoice persisted, with one line and one payment.
        Assert.Equal(1, await _fixture.ScalarOwnerAsync<long>(
            "SELECT count(*) FROM sales.invoices WHERE org_id = @org", ("org", api.OrgId)));
        Assert.Equal(1, await _fixture.ScalarOwnerAsync<long>(
            "SELECT count(*) FROM sales.invoice_lines WHERE org_id = @org", ("org", api.OrgId)));
        Assert.Equal(1, await _fixture.ScalarOwnerAsync<long>(
            "SELECT count(*) FROM sales.payments WHERE org_id = @org", ("org", api.OrgId)));

        // CBMS submission is queued in the same transaction and billing did not wait for CBMS.
        Assert.Equal(1, await _fixture.ScalarOwnerAsync<long>(
            "SELECT count(*) FROM shared.outbox_messages WHERE org_id = @org AND message_type = 'cbms.invoice.submit' AND status = 'pending'",
            ("org", api.OrgId)));
        Assert.Equal(1, await _fixture.ScalarOwnerAsync<long>(
            "SELECT count(*) FROM shared.outbox_messages WHERE org_id = @org AND request_redacted_json IS NOT NULL",
            ("org", api.OrgId)));

        // Purchase bill + invoice journal entries are balanced and posted.
        Assert.True(await _fixture.ScalarOwnerAsync<long>(
            "SELECT count(*) FROM accounting.journal_entries WHERE org_id = @org", ("org", api.OrgId)) >= 2);
        Assert.Equal(0, await _fixture.ScalarOwnerAsync<long>(
            """
            SELECT count(*) FROM (
              SELECT journal_entry_id FROM accounting.journal_lines
              WHERE org_id = @org GROUP BY journal_entry_id HAVING sum(debit) <> sum(credit)
            ) unbalanced
            """, ("org", api.OrgId)));
        Assert.Equal(1, await _fixture.ScalarOwnerAsync<long>(
            "SELECT count(*) FROM shared.audit_log WHERE org_id = @org AND entity_type = 'Invoice' AND action = 'create' AND user_id IS NOT NULL AND device_id IS NOT NULL",
            ("org", api.OrgId)));

        // Detail, receipt and hash-chain verification.
        var detail = await api.GetJsonAsync($"/api/v1/invoices/{invoiceId}");
        Assert.Equal(documentNumber, detail.GetProperty("documentNumber").GetString());
        Assert.Equal("posted", detail.GetProperty("status").GetString());
        Assert.Equal(2m, detail.GetProperty("lines")[0].GetProperty("quantity").GetDecimal());
        Assert.Equal("cash", detail.GetProperty("payments")[0].GetProperty("method").GetString());

        var receipt = await api.GetJsonAsync($"/api/v1/invoices/{invoiceId}/receipt");
        Assert.True(receipt.GetProperty("identityIsSnapshot").GetBoolean());
        Assert.Equal("Test Store", receipt.GetProperty("store").GetProperty("displayName").GetString());
        Assert.Equal(80, receipt.GetProperty("receiptWidthMm").GetInt32());

        var chain = await api.GetJsonAsync($"/api/v1/invoice-chains/verify?branchId={api.BranchId}&series=INV&fiscalYear={Uri.EscapeDataString(fiscalYear)}");
        Assert.True(chain.GetProperty("isValid").GetBoolean());
        Assert.Equal(1, chain.GetProperty("checkedCount").GetInt32());

        // Voiding issues an immutable credit note through manager re-auth; the original invoice is untouched.
        var pin = await api.PostJsonAsync("/api/v1/auth/verify-pin", new { pin = "2468" });
        var reauth = pin.GetProperty("reauthToken").GetString();
        var voidResponse = await api.SendAsync(HttpMethod.Post, $"/api/v1/invoices/{invoiceId}/void",
            new { reason = "Customer returned goods", idempotencyKey = "void-" + Guid.NewGuid().ToString("N") }, reauthToken: reauth);
        var voidJson = await api.ReadJsonAsync(voidResponse);
        Assert.True(voidResponse.IsSuccessStatusCode, voidResponse.StatusCode + " " + voidJson);
        Assert.Equal(invoiceId, voidJson.GetProperty("invoiceId").GetGuid());
        Assert.StartsWith("CN-", voidJson.GetProperty("documentNumber").GetString());
        Assert.Equal(1, await _fixture.ScalarOwnerAsync<long>(
            "SELECT count(*) FROM sales.credit_notes WHERE org_id = @org AND invoice_id = @id", ("org", api.OrgId), ("id", invoiceId)));
        var unchanged = await _fixture.ScalarOwnerAsync<string>(
            "SELECT invoice_hash FROM sales.invoices WHERE id = @id", ("id", invoiceId));
        Assert.Equal(invoiceHash, unchanged);

        // Without re-auth the void is rejected with a clear RFC 7807 error.
        var noReauth = await api.SendAsync(HttpMethod.Post, $"/api/v1/invoices/{invoiceId}/void", new { reason = "again" });
        Assert.Equal(System.Net.HttpStatusCode.Forbidden, noReauth.StatusCode);
        Assert.Equal("reauth_required", (await api.ReadJsonAsync(noReauth)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task ParallelDocumentNumberAllocation_IsUniqueAndGapFree_OnRealConnections()
    {
        using var api = await TestApi.CreateReadyOrgAsync(_fixture, Slug("numbers"), allowNegativeStock: true);
        var productId = await api.CreateProductAsync("NUM-1", "Numbered product");
        const int parallel = 12;

        var responses = await Task.WhenAll(Enumerable.Range(0, parallel).Select(async i =>
        {
            var body = api.InvoiceBody(productId, idempotencyKey: $"parallel-{i}-" + Guid.NewGuid().ToString("N"));
            return await api.SendAsync(HttpMethod.Post, "/api/v1/invoices", body);
        }));

        var bodies = new List<JsonElement>();
        foreach (var response in responses)
        {
            var json = await api.ReadJsonAsync(response);
            Assert.True(response.IsSuccessStatusCode, response.StatusCode + " " + json);
            bodies.Add(json);
        }
        Assert.Equal(parallel, bodies.Select(b => b.GetProperty("invoiceId").GetGuid()).Distinct().Count());
        Assert.Equal(parallel, bodies.Select(b => b.GetProperty("documentNumber").GetString()).Distinct().Count());
        Assert.All(bodies, b => Assert.Matches("^INV-\\d{4}-\\d{3}-\\d{6}$", b.GetProperty("documentNumber").GetString()!));

        var sequences = await _fixture.ScalarOwnerAsync<long>(
            "SELECT count(DISTINCT sequence) FROM sales.invoices WHERE org_id = @org", ("org", api.OrgId));
        Assert.Equal(parallel, sequences);
        var min = await _fixture.ScalarOwnerAsync<long>(
            "SELECT min(sequence) FROM sales.invoices WHERE org_id = @org", ("org", api.OrgId));
        var max = await _fixture.ScalarOwnerAsync<long>(
            "SELECT max(sequence) FROM sales.invoices WHERE org_id = @org", ("org", api.OrgId));
        Assert.Equal(1, min);
        Assert.Equal(parallel, max);

        var fiscalYear = bodies[0].GetProperty("fiscalYear").GetString()!;
        var chain = await api.GetJsonAsync($"/api/v1/invoice-chains/verify?branchId={api.BranchId}&series=INV&fiscalYear={Uri.EscapeDataString(fiscalYear)}");
        Assert.True(chain.GetProperty("isValid").GetBoolean());
        Assert.Equal(parallel, chain.GetProperty("checkedCount").GetInt32());
        Assert.Equal(parallel, await _fixture.ScalarOwnerAsync<long>(
            "SELECT last_chain_sequence FROM sales.invoice_chain_heads WHERE org_id = @org", ("org", api.OrgId)));
    }

    [Fact]
    public async Task ParallelStockDeduction_PreventsOverselling_AndRollsBackRejectedInvoices()
    {
        using var api = await TestApi.CreateReadyOrgAsync(_fixture, Slug("stock"), allowNegativeStock: false);
        var productId = await api.CreateProductAsync("STK-1", "Scarce product");
        await api.StockInAsync(productId, 10m);

        const int parallel = 20;
        var responses = await Task.WhenAll(Enumerable.Range(0, parallel).Select(async i =>
        {
            var body = api.InvoiceBody(productId, idempotencyKey: $"stock-{i}-" + Guid.NewGuid().ToString("N"));
            var response = await api.SendAsync(HttpMethod.Post, "/api/v1/invoices", body);
            var json = await api.ReadJsonAsync(response);
            return (Response: response, Json: json);
        }));

        var accepted = responses.Where(r => r.Response.IsSuccessStatusCode).ToList();
        var rejected = responses.Where(r => !r.Response.IsSuccessStatusCode).ToList();
        Assert.Equal(10, accepted.Count);
        Assert.Equal(10, rejected.Count);
        Assert.All(rejected, r =>
        {
            Assert.Equal(System.Net.HttpStatusCode.Conflict, r.Response.StatusCode);
            Assert.Equal("insufficient_stock", r.Json.GetProperty("code").GetString());
        });

        Assert.Equal(0m, await _fixture.ScalarOwnerAsync<decimal>(
            "SELECT quantity FROM inventory.stock_balances WHERE org_id = @org AND product_id = @product",
            ("org", api.OrgId), ("product", productId)));
        Assert.Equal(10, await _fixture.ScalarOwnerAsync<long>(
            "SELECT count(*) FROM sales.invoices WHERE org_id = @org", ("org", api.OrgId)));
        // Rejected transactions rolled back their document numbers: no gaps, no orphan lines/payments.
        Assert.Equal(10, await _fixture.ScalarOwnerAsync<long>(
            "SELECT count(DISTINCT sequence) FROM sales.invoices WHERE org_id = @org", ("org", api.OrgId)));
        Assert.Equal(0, await _fixture.ScalarOwnerAsync<long>(
            "SELECT count(*) FROM sales.invoice_lines l LEFT JOIN sales.invoices i ON i.id = l.invoice_id WHERE i.id IS NULL"));
        Assert.Equal(10, await _fixture.ScalarOwnerAsync<long>(
            "SELECT count(*) FROM inventory.stock_ledger WHERE org_id = @org AND reference_type = 'invoice'", ("org", api.OrgId)));
        Assert.Equal(0, await _fixture.ScalarOwnerAsync<long>(
            "SELECT count(*) FROM inventory.stock_balances WHERE org_id = @org AND quantity < 0", ("org", api.OrgId)));
    }

    [Fact]
    public async Task ChainVerification_ReportsFirstBrokenRow_WhenHistoricalRowIsTamperedWith()
    {
        using var api = await TestApi.CreateReadyOrgAsync(_fixture, Slug("chain"), allowNegativeStock: true);
        var productId = await api.CreateProductAsync("CHAIN-1", "Chain product");
        var invoices = new List<JsonElement>();
        for (var i = 0; i < 3; i++)
            invoices.Add(await api.PostInvoiceAsync(api.InvoiceBody(productId, idempotencyKey: $"chain-{i}-" + Guid.NewGuid().ToString("N"))));

        var fiscalYear = invoices[0].GetProperty("fiscalYear").GetString()!;
        var url = $"/api/v1/invoice-chains/verify?branchId={api.BranchId}&series=INV&fiscalYear={Uri.EscapeDataString(fiscalYear)}";
        Assert.True((await api.GetJsonAsync(url)).GetProperty("isValid").GetBoolean());

        var secondId = invoices[1].GetProperty("invoiceId").GetGuid();
        await _fixture.ExecuteOwnerAsync("ALTER TABLE sales.invoices DISABLE TRIGGER USER");
        try
        {
            await _fixture.ExecuteOwnerAsync("UPDATE sales.invoices SET total_amount = total_amount + 1 WHERE id = @id", ("id", secondId));
        }
        finally
        {
            await _fixture.ExecuteOwnerAsync("ALTER TABLE sales.invoices ENABLE TRIGGER USER");
        }

        var broken = await api.GetJsonAsync(url);
        Assert.False(broken.GetProperty("isValid").GetBoolean());
        Assert.Equal(3, broken.GetProperty("checkedCount").GetInt32());
        var issue = broken.GetProperty("firstBrokenRow");
        Assert.Equal(secondId, issue.GetProperty("invoiceId").GetGuid());
        Assert.Equal(invoices[1].GetProperty("documentNumber").GetString(), issue.GetProperty("documentNumber").GetString());
        Assert.Equal(2, issue.GetProperty("chainSequence").GetInt32());
        Assert.Equal("invoice_hash_mismatch", issue.GetProperty("reason").GetString());

        // The append-only trigger is active again.
        var ex = await Assert.ThrowsAsync<Npgsql.PostgresException>(() =>
            _fixture.ExecuteOwnerAsync("DELETE FROM sales.invoices WHERE id = @id", ("id", secondId)));
        Assert.Equal("23001", ex.SqlState);
    }
}
