using System.Text.Json;
using Ims.Shared.Errors;
using Ims.Shared.Money;
using Ims.Shared.Serialization;

namespace Ims.Modules.Sales;

/// <summary>
/// Builds the canonical invoice JSON defined in docs/decisions.md and computes SHA-256(prevHash || canonical JSON ...).
/// Canonical JSON: object keys sorted ordinal, compact separators, invariant culture, fixed decimal scales
/// (money 2, qty 4, rates 2), timestamps UTC with microsecond precision, lowercase uuid/hex, UTF-8 without BOM.
/// </summary>
public static class InvoiceCanonicalizer
{
    public const string GenesisPrevHash = "0000000000000000000000000000000000000000000000000000000000000000";

    private static readonly JsonSerializerOptions SnapshotJsonOptions = new(JsonSerializerDefaults.Web);

    public static string BuildInvoiceHash(Invoice invoice, IReadOnlyList<InvoiceLine> lines, IReadOnlyList<Payment> payments)
    {
        var node = BuildCanonicalNode(invoice, lines, payments);
        return CanonicalJson.Sha256Hex(CanonicalJson.WriteUtf8(node));
    }

    public static string CanonicalDocumentJson(Invoice invoice, IReadOnlyList<InvoiceLine> lines, IReadOnlyList<Payment> payments) =>
        CanonicalJson.Write(BuildCanonicalNode(invoice, lines, payments));

    public static CanonicalNode BuildCanonicalNode(Invoice invoice, IReadOnlyList<InvoiceLine> lines, IReadOnlyList<Payment> payments)
    {
        var store = BuildStoreNode(invoice.StoreSnapshotJson);
        var lineNodes = lines.OrderBy(l => l.LineNumber).Select(l => CanonicalNode.Object(
            ("lineNumber", CanonicalNode.Integer(l.LineNumber)),
            ("productId", NullableUuid(l.ProductId)),
            ("sku", CanonicalNode.String(l.Sku)),
            ("description", CanonicalNode.String(l.Description)),
            ("unitName", CanonicalNode.String(l.UnitName)),
            ("quantity", CanonicalNode.Number(MoneyMath.RoundQuantity(l.Quantity), MoneyMath.QuantityScale)),
            ("unitPrice", CanonicalNode.Number(MoneyMath.RoundMoney(l.UnitPrice), MoneyMath.MoneyScale)),
            ("discountAmount", CanonicalNode.Number(MoneyMath.RoundMoney(l.DiscountAmount), MoneyMath.MoneyScale)),
            ("vatRate", CanonicalNode.Number(MoneyMath.RoundRate(l.VatRate), MoneyMath.RateScale)),
            ("grossAmount", CanonicalNode.Number(MoneyMath.RoundMoney(l.GrossAmount), MoneyMath.MoneyScale)),
            ("taxableAmount", CanonicalNode.Number(MoneyMath.RoundMoney(l.TaxableAmount), MoneyMath.MoneyScale)),
            ("vatAmount", CanonicalNode.Number(MoneyMath.RoundMoney(l.VatAmount), MoneyMath.MoneyScale)),
            ("lineTotal", CanonicalNode.Number(MoneyMath.RoundMoney(l.LineTotal), MoneyMath.MoneyScale))
        )).ToList();

        var paymentNodes = payments.OrderBy(p => p.Sequence).Select(p => CanonicalNode.Object(
            ("sequence", CanonicalNode.Integer(p.Sequence)),
            ("method", CanonicalNode.String(p.Method)),
            ("amount", CanonicalNode.Number(MoneyMath.RoundMoney(p.Amount), MoneyMath.MoneyScale)),
            ("reference", CanonicalNode.String(p.Reference))
        )).ToList();

        var reasons = (invoice.ReviewReasons ?? Array.Empty<string>()).OrderBy(r => r, StringComparer.Ordinal)
            .Select(r => CanonicalNode.String(r)).ToList();

        return CanonicalNode.Object(
            ("orgId", CanonicalNode.String(invoice.OrgId.ToString("D"))),
            ("branchId", CanonicalNode.String(invoice.BranchId.ToString("D"))),
            ("series", CanonicalNode.String(invoice.Series)),
            ("fiscalYear", CanonicalNode.String(invoice.FiscalYear)),
            ("documentNumber", CanonicalNode.String(invoice.DocumentNumber)),
            ("sequence", CanonicalNode.Integer(invoice.Sequence)),
            ("chainSequence", CanonicalNode.Integer(invoice.ChainSequence)),
            ("status", CanonicalNode.String(invoice.Status)),
            ("source", CanonicalNode.String(invoice.Source)),
            ("bsDate", CanonicalNode.String(invoice.BsDate)),
            ("pricesVatInclusive", CanonicalNode.Bool(invoice.PricesVatInclusive)),
            ("occurredAtUtc", CanonicalNode.String(CanonicalTime.FormatUtc(invoice.OccurredAtUtc))),
            ("postedAtUtc", CanonicalNode.String(CanonicalTime.FormatUtc(invoice.PostedAtUtc))),
            ("customerId", NullableUuid(invoice.CustomerId)),
            ("warehouseId", CanonicalNode.String(invoice.WarehouseId.ToString("D"))),
            ("cashierUserId", NullableUuid(invoice.CashierUserId)),
            ("deviceId", NullableUuid(invoice.DeviceId)),
            ("taxableAmount", CanonicalNode.Number(MoneyMath.RoundMoney(invoice.TaxableAmount), MoneyMath.MoneyScale)),
            ("vatAmount", CanonicalNode.Number(MoneyMath.RoundMoney(invoice.VatAmount), MoneyMath.MoneyScale)),
            ("totalAmount", CanonicalNode.Number(MoneyMath.RoundMoney(invoice.TotalAmount), MoneyMath.MoneyScale)),
            ("paidAmount", CanonicalNode.Number(MoneyMath.RoundMoney(invoice.PaidAmount), MoneyMath.MoneyScale)),
            ("changeDue", CanonicalNode.Number(MoneyMath.RoundMoney(invoice.ChangeDue), MoneyMath.MoneyScale)),
            ("flaggedForReview", CanonicalNode.Bool(invoice.FlaggedForReview)),
            ("reviewReasons", CanonicalNode.Array(reasons)),
            ("notes", CanonicalNode.String(invoice.Notes)),
            ("lines", CanonicalNode.Array(lineNodes)),
            ("payments", CanonicalNode.Array(paymentNodes)),
            ("store", store),
            ("prevHash", CanonicalNode.String(invoice.PrevHash))
        );
    }

    private static CanonicalNode NullableUuid(Guid? value) =>
        value.HasValue ? CanonicalNode.String(value.Value.ToString("D")) : CanonicalNode.Null;

    private static CanonicalNode BuildStoreNode(string snapshotJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(snapshotJson) ? "{}" : snapshotJson);
            var root = doc.RootElement;
            string? Get(string name) => root.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;
            bool GetBool(string name) => root.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.True;
            return CanonicalNode.Object(
                ("slug", CanonicalNode.String(Get("slug"))),
                ("displayName", CanonicalNode.String(Get("displayName"))),
                ("legalName", CanonicalNode.String(Get("legalName"))),
                ("pan", CanonicalNode.String(Get("pan"))),
                ("vatRegistered", CanonicalNode.Bool(GetBool("vatRegistered"))),
                ("vatNumber", CanonicalNode.String(Get("vatNumber"))),
                ("address", CanonicalNode.String(Get("address"))),
                ("phone", CanonicalNode.String(Get("phone"))),
                ("email", CanonicalNode.String(Get("email"))),
                ("invoiceHeaderNote", CanonicalNode.String(Get("invoiceHeaderNote"))),
                ("logoUrl", CanonicalNode.String(Get("logoUrl")))
            );
        }
        catch (JsonException ex)
        {
            throw new DomainException(ErrorCodes.InvalidState, "Stored invoice identity snapshot is not valid JSON.", 500, inner: ex);
        }
    }
}
