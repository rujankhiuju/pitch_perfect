namespace Ims.Shared.Contracts;

public sealed record TaxCalculationInput(
    decimal Quantity,
    decimal UnitPrice,
    decimal DiscountAmount,
    decimal VatRate,
    bool PriceIncludesVat);

public sealed record TaxCalculationResult(
    decimal Gross,
    decimal Discount,
    decimal TaxableAmount,
    decimal VatAmount,
    decimal LineTotal,
    decimal UnitPriceExVat,
    decimal UnitPriceInclVat);

/// <summary>
/// Computes VAT per line: qty*rate -> discount -> net -> VAT -> line total.
/// VAT and totals are rounded to 2 decimals per line and then summed; tax is never computed on a rounded sum of lines.
/// </summary>
public interface ITaxCalculator
{
    TaxCalculationResult CalculateLine(TaxCalculationInput input);
}
