using Ims.Modules.Tax;
using Ims.Shared.Contracts;
using Ims.Shared.Errors;
using Ims.Shared.Money;

namespace Ims.UnitTests;

public sealed class MoneyAndVatTests
{
    [Theory]
    [InlineData("1.005", "1.01")]
    [InlineData("1.015", "1.02")]
    [InlineData("-1.005", "-1.01")]
    [InlineData("2.344", "2.34")]
    [InlineData("2.345", "2.35")]
    [InlineData("0", "0.00")]
    public void RoundMoney_UsesAwayFromZeroMidpoint(string input, string expected)
    {
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture),
            MoneyMath.RoundMoney(decimal.Parse(input, System.Globalization.CultureInfo.InvariantCulture)));
    }

    [Fact]
    public void QuantityAndRateRounding_UseAwayFromZero_AndFixedFormats()
    {
        Assert.Equal(1.2346m, MoneyMath.RoundQuantity(1.23455m));
        Assert.Equal(13.13m, MoneyMath.RoundRate(13.125m));
        Assert.Equal("1.2346", MoneyMath.FormatQuantity(1.23455m));
        Assert.Equal("13.13", MoneyMath.FormatRate(13.125m));
        Assert.Equal("1.00", MoneyMath.FormatMoney(1m));
        Assert.True(MoneyMath.HasMoneyScale(1.10m));
        Assert.False(MoneyMath.HasMoneyScale(1.101m));
    }

    [Fact]
    public void ExclusiveVat_ComputesRoundTaxPerLine_ThenSumsRoundedTax()
    {
        var calc = new VatTaxCalculator();
        // 3 lines each 33.33 @ 13% -> tax 4.3329 -> 4.33 per line; rounded total-tax would be 13.00.
        var lines = Enumerable.Range(0, 3)
            .Select(_ => calc.CalculateLine(new TaxCalculationInput(1m, 33.33m, 0m, 13m, false)))
            .ToList();
        Assert.All(lines, l => Assert.Equal(4.33m, l.VatAmount));
        Assert.Equal(12.99m, lines.Sum(l => l.VatAmount));
        Assert.Equal(37.66m, lines[0].LineTotal);
        Assert.Equal(33.33m, lines[0].TaxableAmount);

        var result = lines[0];
        Assert.Equal(33.33m, result.Gross);
        Assert.Equal(0m, result.Discount);
        Assert.Equal(33.33m, result.UnitPriceExVat);
        Assert.Equal(37.66m, result.UnitPriceInclVat);
    }

    [Fact]
    public void InclusiveVat_BackCalculatesTaxableAndVat_WithHalfAwayFromZero()
    {
        var calc = new VatTaxCalculator();
        var result = calc.CalculateLine(new TaxCalculationInput(1m, 113m, 0m, 13m, true));
        Assert.Equal(113m, result.Gross);
        Assert.Equal(100m, result.TaxableAmount);
        Assert.Equal(13.00m, result.VatAmount);
        Assert.Equal(113m, result.LineTotal);
        Assert.Equal(100m, result.UnitPriceExVat);
        Assert.Equal(113m, result.UnitPriceInclVat);

        // 10.00 inclusive at 13% => net 8.849557.. -> 8.85, vat = 1.15.
        var second = calc.CalculateLine(new TaxCalculationInput(1m, 10m, 0m, 13m, true));
        Assert.Equal(8.85m, second.TaxableAmount);
        Assert.Equal(1.15m, second.VatAmount);
    }

    [Fact]
    public void Discount_IsAppliedBeforeVat_OnExactGross()
    {
        var calc = new VatTaxCalculator();
        // Unit price is rounded to 2 decimals first: 3 * 33.33 = 99.99; discount 10 -> taxable 89.99 -> vat 11.70 -> total 101.69.
        var result = calc.CalculateLine(new TaxCalculationInput(3m, 33.3333m, 10m, 13m, false));
        Assert.Equal(99.99m, result.Gross);
        Assert.Equal(89.99m, result.TaxableAmount);
        Assert.Equal(11.70m, result.VatAmount);
        Assert.Equal(101.69m, result.LineTotal);
        Assert.Equal(37.66m, result.UnitPriceInclVat);
    }

    [Fact]
    public void ZeroRatedAndMidpointTax_AreRoundedAwayFromZero()
    {
        var calc = new VatTaxCalculator();
        var zero = calc.CalculateLine(new TaxCalculationInput(2m, 50m, 0m, 0m, false));
        Assert.Equal(0m, zero.VatAmount);
        Assert.Equal(100m, zero.LineTotal);

        // 0.50 * 1% = 0.005 -> 0.01
        var midpoint = calc.CalculateLine(new TaxCalculationInput(1m, 0.50m, 0m, 1m, false));
        Assert.Equal(0.01m, midpoint.VatAmount);
        Assert.Equal(0.51m, midpoint.LineTotal);
    }

    [Theory]
    [InlineData(0, 10, 0, 13, false)]
    [InlineData(-1, 10, 0, 13, false)]
    [InlineData(1, -1, 0, 13, false)]
    [InlineData(1, 10, -1, 13, false)]
    [InlineData(1, 10, 0, -1, false)]
    [InlineData(1, 10, 0, 101, false)]
    [InlineData(1, 10, 11, 13, false)]
    public void InvalidInputs_ThrowValidationDomainException(decimal qty, decimal price, decimal discount, decimal rate, bool inclusive)
    {
        var calc = new VatTaxCalculator();
        var ex = Assert.Throws<DomainException>(() => calc.CalculateLine(new TaxCalculationInput(qty, price, discount, rate, inclusive)));
        Assert.Equal(ErrorCodes.ValidationFailed, ex.Code);
        Assert.Equal(400, ex.StatusCode);
    }
}
