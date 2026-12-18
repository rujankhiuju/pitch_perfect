using System.Globalization;

namespace Ims.Shared.Money;

/// <summary>
/// Central rounding rules. All monetary rounding uses MidpointRounding.AwayFromZero.
/// Money: NUMERIC(18,2), Quantities and unit costs: NUMERIC(18,4), Tax rates: NUMERIC(5,2).
/// </summary>
public static class MoneyMath
{
    public const int MoneyScale = 2;
    public const int QuantityScale = 4;
    public const int RateScale = 2;
    public const decimal MaxMoney = 9_999_999_999_999_999.99m;
    public const decimal MaxQuantity = 9_999_999_999_999.9999m;

    public static decimal RoundMoney(decimal value) => decimal.Round(value, MoneyScale, MidpointRounding.AwayFromZero);

    public static decimal RoundQuantity(decimal value) => decimal.Round(value, QuantityScale, MidpointRounding.AwayFromZero);

    public static decimal RoundCost(decimal value) => decimal.Round(value, QuantityScale, MidpointRounding.AwayFromZero);

    public static decimal RoundRate(decimal value) => decimal.Round(value, RateScale, MidpointRounding.AwayFromZero);

    public static bool HasMoneyScale(decimal value) => value == RoundMoney(value);

    public static bool HasQuantityScale(decimal value) => value == RoundQuantity(value);

    public static string FormatMoney(decimal value) => RoundMoney(value).ToString("F2", CultureInfo.InvariantCulture);

    public static string FormatQuantity(decimal value) => RoundQuantity(value).ToString("F4", CultureInfo.InvariantCulture);

    public static string FormatRate(decimal value) => RoundRate(value).ToString("F2", CultureInfo.InvariantCulture);
}
