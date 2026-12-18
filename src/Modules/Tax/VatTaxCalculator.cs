using Ims.Shared.Contracts;
using Ims.Shared.Errors;
using Ims.Shared.Money;

namespace Ims.Modules.Tax;

/// <summary>
/// Per-line VAT calculation. All rounding uses MidpointRounding.AwayFromZero.
/// Exclusive pricing: net = round(qty * price - discount, 2); vat = round(net * rate / 100, 2); total = net + vat.
/// Inclusive pricing: total = round(qty * price, 2) - discount; net = round(total / (1 + rate/100), 2); vat = total - net.
/// </summary>
public sealed class VatTaxCalculator : ITaxCalculator
{
    public TaxCalculationResult CalculateLine(TaxCalculationInput input)
    {
        if (input.VatRate < 0m || input.VatRate > 100m)
            throw DomainException.Validation("VAT rate must be between 0 and 100.");
        if (input.Quantity <= 0m)
            throw DomainException.Validation("Line quantity must be greater than zero.");
        if (input.UnitPrice < 0m)
            throw DomainException.Validation("Line unit price cannot be negative.");
        if (input.DiscountAmount < 0m)
            throw DomainException.Validation("Line discount cannot be negative.");

        var quantity = MoneyMath.RoundQuantity(input.Quantity);
        var unitPrice = MoneyMath.RoundMoney(input.UnitPrice);
        var discount = MoneyMath.RoundMoney(input.DiscountAmount);
        var rate = MoneyMath.RoundRate(input.VatRate);
        var grossRaw = quantity * unitPrice;
        var gross = MoneyMath.RoundMoney(grossRaw);
        if (discount > gross)
            throw DomainException.Validation("Line discount cannot exceed the line gross amount.");

        var factor = 1m + (rate / 100m);
        decimal taxable;
        decimal vat;
        decimal lineTotal;

        if (input.PriceIncludesVat)
        {
            lineTotal = gross - discount;
            taxable = MoneyMath.RoundMoney(lineTotal / factor);
            vat = lineTotal - taxable;
        }
        else
        {
            taxable = MoneyMath.RoundMoney(grossRaw - discount);
            vat = MoneyMath.RoundMoney(taxable * rate / 100m);
            lineTotal = taxable + vat;
        }

        var unitPriceExVat = input.PriceIncludesVat ? MoneyMath.RoundMoney(unitPrice / factor) : unitPrice;
        var unitPriceInclVat = input.PriceIncludesVat ? unitPrice : MoneyMath.RoundMoney(unitPrice * factor);

        return new TaxCalculationResult(
            gross,
            discount,
            taxable,
            vat,
            lineTotal,
            unitPriceExVat,
            unitPriceInclVat);
    }
}
