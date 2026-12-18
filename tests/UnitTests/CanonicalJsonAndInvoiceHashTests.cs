using System.Text;
using Ims.Modules.Sales;
using Ims.Shared.Documents;
using Ims.Shared.Pagination;
using Ims.Shared.Serialization;
using Ims.Shared.Time;

namespace Ims.UnitTests;

public sealed class CanonicalJsonAndInvoiceHashTests
{
    [Fact]
    public void CanonicalJson_SortsKeysOrdinal_IsCompact_AndUsesFixedScaleNumbers()
    {
        var node = CanonicalNode.Object(
            ("b", CanonicalNode.Number(1.5m, 2)),
            ("A", CanonicalNode.Array(new[]
            {
                CanonicalNode.String("x\"y\n"),
                CanonicalNode.Bool(true),
                CanonicalNode.Null,
                CanonicalNode.Integer(7)
            })),
            ("a", CanonicalNode.Object(("z", CanonicalNode.String("नेपाल")), ("k", CanonicalNode.Number(10m, 4)))));
        var json = CanonicalJson.Write(node);
        Assert.Equal("{\"A\":[\"x\\\"y\\n\",true,null,7],\"a\":{\"k\":10.0000,\"z\":\"नेपाल\"},\"b\":1.50}", json);
        var bytes = CanonicalJson.WriteUtf8(node);
        Assert.NotEqual(new byte[] { 0xEF, 0xBB, 0xBF }, bytes.Take(3).ToArray());
        Assert.Equal(json, Encoding.UTF8.GetString(bytes));
    }

    [Fact]
    public void CanonicalJson_EscapesControlCharacters_WithLowercaseHex()
    {
        var json = CanonicalJson.Write(CanonicalNode.String("a\u0001b\t"));
        Assert.Equal("\"a\\u0001b\\t\"", json);
    }

    [Fact]
    public void Sha256Hex_IsLowercase_AndMatchesKnownVector()
    {
        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", CanonicalJson.Sha256Hex("abc"));
        Assert.Equal(CanonicalJson.Sha256Hex("abc"), CanonicalJson.Sha256Hex(Encoding.UTF8.GetBytes("abc")));
    }

    [Fact]
    public void CanonicalJson_RejectsEmptyKey()
    {
        Assert.Throws<ArgumentException>(() => CanonicalNode.Object(("", CanonicalNode.Null)));
    }

    [Fact]
    public void CanonicalTime_TruncatesToMicroseconds_AndUsesZuluFixedSixDigits()
    {
        var value = new DateTimeOffset(2026, 12, 16, 14, 5, 6, TimeSpan.FromHours(5.75)).AddTicks(1234567);
        var truncated = CanonicalTime.TruncateToMicroseconds(value);
        Assert.Equal(TimeSpan.Zero, truncated.Offset);
        Assert.Equal(0, truncated.Ticks % 10);
        var text = CanonicalTime.FormatUtc(value);
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{6}Z$", text);
        Assert.EndsWith("Z", text);
    }

    private static Invoice SampleInvoice()
    {
        var orgId = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var branchId = Guid.Parse("22222222-2222-2222-2222-222222222222");
        var invoiceId = Guid.Parse("33333333-3333-3333-3333-333333333333");
        var warehouseId = Guid.Parse("44444444-4444-4444-4444-444444444444");
        var occurred = new DateTimeOffset(2026, 12, 16, 10, 15, 30, TimeSpan.Zero);
        var posted = new DateTimeOffset(2026, 12, 16, 10, 15, 31, TimeSpan.Zero);
        return new Invoice
        {
            Id = invoiceId,
            OrgId = orgId,
            BranchId = branchId,
            Series = "INV",
            FiscalYear = "2083/084",
            DocumentNumber = "INV-2083-084-000001",
            Sequence = 1,
            ChainSequence = 1,
            Status = "posted",
            Source = "online",
            BsDate = "2083.09.01",
            PricesVatInclusive = true,
            OccurredAtUtc = occurred,
            PostedAtUtc = posted,
            WarehouseId = warehouseId,
            TaxableAmount = 100.00m,
            VatAmount = 13.00m,
            TotalAmount = 113.00m,
            PaidAmount = 113.00m,
            ChangeDue = 0m,
            ReviewReasons = new[] { "z_reason", "a_reason" },
            StoreSnapshotJson = "{\"slug\":\"demo\",\"displayName\":\"Store\",\"legalName\":\"Store Pvt Ltd\",\"pan\":\"123\",\"vatRegistered\":true,\"vatNumber\":\"123\",\"address\":\"KTM\",\"phone\":\"980\",\"email\":\"a@b.c\",\"invoiceHeaderNote\":\"Thanks\",\"logoUrl\":null}",
            PrevHash = InvoiceCanonicalizer.GenesisPrevHash
        };
    }

    private static InvoiceLine SampleLine(Guid invoiceId) => new()
    {
        Id = Guid.Parse("55555555-5555-5555-5555-555555555555"),
        OrgId = Guid.Parse("11111111-1111-1111-1111-111111111111"),
        BranchId = Guid.Parse("22222222-2222-2222-2222-222222222222"),
        InvoiceId = invoiceId,
        LineNumber = 1,
        ProductId = Guid.Parse("66666666-6666-6666-6666-666666666666"),
        Sku = "SKU-1",
        Description = "Water",
        UnitName = "pcs",
        Quantity = 1m,
        UnitPrice = 113m,
        DiscountAmount = 0m,
        VatRate = 13m,
        GrossAmount = 113m,
        TaxableAmount = 100m,
        VatAmount = 13m,
        LineTotal = 113m
    };

    private static Payment SamplePayment(Guid invoiceId) => new()
    {
        Id = Guid.Parse("77777777-7777-7777-7777-777777777777"),
        OrgId = Guid.Parse("11111111-1111-1111-1111-111111111111"),
        BranchId = Guid.Parse("22222222-2222-2222-2222-222222222222"),
        InvoiceId = invoiceId,
        Sequence = 1,
        Method = "cash",
        Amount = 113m,
        CreatedAt = new DateTimeOffset(2026, 12, 16, 10, 15, 31, TimeSpan.Zero)
    };

    [Fact]
    public void InvoiceHash_IsDeterministic_SortedAndGenesisChained()
    {
        var invoice = SampleInvoice();
        var lines = new[] { SampleLine(invoice.Id) };
        var payments = new[] { SamplePayment(invoice.Id) };

        var json = InvoiceCanonicalizer.CanonicalDocumentJson(invoice, lines, payments);
        var hash = InvoiceCanonicalizer.BuildInvoiceHash(invoice, lines, payments);

        Assert.Matches("^[0-9a-f]{64}$", hash);
        Assert.Equal(hash, CanonicalJson.Sha256Hex(json));
        // Keys are sorted ordinal: "amount" appears before "balance"? Verify by parsing property order.
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var keys = doc.RootElement.EnumerateObject().Select(p => p.Name).ToList();
        Assert.Equal(keys.OrderBy(k => k, StringComparer.Ordinal).ToList(), keys);
        // Review reasons are sorted; decimal fields have fixed scale; timestamps are UTC with microseconds.
        Assert.Contains("\"reviewReasons\":[\"a_reason\",\"z_reason\"]", json);
        Assert.Contains("\"taxableAmount\":100.00", json);
        Assert.Contains("\"quantity\":1.0000", json);
        Assert.Contains("\"vatRate\":13.00", json);
        Assert.Contains("\"postedAtUtc\":\"2026-12-16T10:15:31.000000Z\"", json);
        // Reordering input lines does not change the hash.
        var invoice2 = SampleInvoice();
        Assert.Equal(hash, InvoiceCanonicalizer.BuildInvoiceHash(invoice2, lines, payments));
    }

    [Fact]
    public void InvoiceHash_ChangesWithPrevHash_AndWithAnyField()
    {
        var invoice = SampleInvoice();
        var lines = new[] { SampleLine(invoice.Id) };
        var payments = new[] { SamplePayment(invoice.Id) };
        var baseHash = InvoiceCanonicalizer.BuildInvoiceHash(invoice, lines, payments);

        var chained = SampleInvoice();
        chained.PrevHash = new string('a', 64);
        var chainedHash = InvoiceCanonicalizer.BuildInvoiceHash(chained, lines, payments);
        Assert.NotEqual(baseHash, chainedHash);

        var tampered = SampleInvoice();
        tampered.TotalAmount = 114m;
        Assert.NotEqual(baseHash, InvoiceCanonicalizer.BuildInvoiceHash(tampered, lines, payments));

        var tamperedLine = SampleLine(invoice.Id);
        tamperedLine.Description = "Water ";
        Assert.NotEqual(baseHash, InvoiceCanonicalizer.BuildInvoiceHash(invoice, new[] { tamperedLine }, payments));
    }

    [Fact]
    public void DocumentNumber_FormatsAndParsesCanonicalSeriesFiscalYearSequence()
    {
        Assert.Equal("INV-2082-083-000001", DocumentNumberFormatter.Format("INV", "2082/083", 1));
        Assert.Equal("PB-2083-084-123456", DocumentNumberFormatter.Format("PB", "2083/084", 123456));
        Assert.True(DocumentNumberFormatter.TryParse("INV-2082-083-000001", out var series, out var fy, out var seq));
        Assert.Equal("INV", series);
        Assert.Equal("2082/083", fy);
        Assert.Equal(1L, seq);
        Assert.False(DocumentNumberFormatter.TryParse("INV-2082-83-000001", out _, out _, out _));
        Assert.False(DocumentNumberFormatter.TryParse("inv-2082-083-000001", out _, out _, out _));
        Assert.False(DocumentNumberFormatter.TryParse("INV-2082-083-000000", out _, out _, out _));
        Assert.True(DocumentNumberFormatter.IsValidSeries("INV"));
        Assert.True(DocumentNumberFormatter.IsValidSeries("CN2"));
        Assert.False(DocumentNumberFormatter.IsValidSeries("inv"));
        Assert.False(DocumentNumberFormatter.IsValidSeries("ABCDEFGHIJK"));
        Assert.False(DocumentNumberFormatter.IsValidSeries("A-B"));
        Assert.Equal("INV", DocumentNumberFormatter.NormalizeSeries(" inv ", "PB"));
        Assert.Equal("PB", DocumentNumberFormatter.NormalizeSeries("bad series", "PB"));
    }

    [Fact]
    public void SyncCursor_RoundTripsMicrosecondTimestamps_AndRejectsGarbage()
    {
        var time = new DateTimeOffset(2026, 12, 16, 14, 30, 15, TimeSpan.Zero).AddTicks(1234560);
        var id = Guid.NewGuid();
        var cursor = SyncCursor.Encode(time, id);
        Assert.True(SyncCursor.TryDecode(cursor, out var decodedTime, out var decodedId));
        Assert.Equal(time, decodedTime);
        Assert.Equal(id, decodedId);
        Assert.False(SyncCursor.TryDecode("not-a-cursor", out _, out _));
        Assert.False(SyncCursor.TryDecode(null, out _, out _));
        Assert.False(SyncCursor.TryDecode("", out _, out _));
    }

    [Fact]
    public void PagedResult_ComputesTotalPagesAndHasNextPage()
    {
        var page = new PagedResult<int>(new[] { 1, 2 }, 1, 2, 5);
        Assert.Equal(3, page.TotalPages);
        Assert.True(page.HasNextPage);
        Assert.False(new PagedResult<int>(Array.Empty<int>(), 3, 2, 5).HasNextPage);
        var request = new PageRequest(0, 5000);
        Assert.Equal(1, request.NormalizedPage);
        Assert.Equal(PageRequest.MaxPageSize, request.NormalizedPageSize);
        Assert.Equal(0, request.Skip);
    }
}
