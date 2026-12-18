using System.Globalization;
using Ims.Shared.Errors;

namespace Ims.Shared.Time;

/// <summary>Bikram Sambat date. Canonical string format is YYYY.MM.DD (zero-padded).</summary>
public readonly record struct BsDate(int Year, int Month, int Day) : IComparable<BsDate>
{
    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"{Year:D4}.{Month:D2}.{Day:D2}");

    public static bool TryParse(string? value, out BsDate date)
    {
        date = default;
        if (string.IsNullOrWhiteSpace(value)) return false;
        var parts = value.Split('.');
        if (parts.Length != 3) return false;
        if (parts[0].Length != 4 || parts[1].Length != 2 || parts[2].Length != 2) return false;
        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var y) ||
            !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var m) ||
            !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var d))
            return false;
        if (y < 1900 || y > 2200 || m < 1 || m > 12 || d < 1 || d > 32) return false;
        date = new BsDate(y, m, d);
        return true;
    }

    public static BsDate Parse(string? value) =>
        TryParse(value, out var date)
            ? date
            : throw new DomainException(ErrorCodes.InvalidBsDate, $"'{value}' is not a valid BS date in YYYY.MM.DD format.");

    public int CompareTo(BsDate other)
    {
        var cmp = Year.CompareTo(other.Year);
        if (cmp != 0) return cmp;
        cmp = Month.CompareTo(other.Month);
        return cmp != 0 ? cmp : Day.CompareTo(other.Day);
    }

    public static bool operator <(BsDate left, BsDate right) => left.CompareTo(right) < 0;
    public static bool operator >(BsDate left, BsDate right) => left.CompareTo(right) > 0;
    public static bool operator <=(BsDate left, BsDate right) => left.CompareTo(right) <= 0;
    public static bool operator >=(BsDate left, BsDate right) => left.CompareTo(right) >= 0;
}

public static class NepalTime
{
    /// <summary>Nepal Standard Time is UTC+05:45 all year (no daylight saving).</summary>
    public static readonly TimeSpan Offset = TimeSpan.FromMinutes(345);

    public static DateTimeOffset ToKathmandu(DateTimeOffset utc) => utc.ToOffset(Offset);

    public static DateOnly ToKathmanduDate(DateTimeOffset utc)
    {
        var local = ToKathmandu(utc);
        return DateOnly.FromDateTime(local.DateTime);
    }

    public static DateTimeOffset UtcNow() => DateTimeOffset.UtcNow;
}

/// <summary>Fiscal year in Nepal starts on 1 Shrawan (BS month 4, day 1). Format YYYY/YYY, e.g. 2082/083.</summary>
public readonly record struct FiscalYear(int StartBsYear)
{
    public int EndThreeDigit => (StartBsYear + 1) % 1000;

    /// <summary>Fiscal year display format YYYY/YYY, e.g. 2082/083.</summary>
    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"{StartBsYear:D4}/{EndThreeDigit:D3}");

    public static FiscalYear FromStartYear(int startYear)
    {
        if (startYear < 1900 || startYear > 2200)
            throw new DomainException(ErrorCodes.ValidationFailed, "Invalid fiscal year start.");
        return new FiscalYear(startYear);
    }
}
