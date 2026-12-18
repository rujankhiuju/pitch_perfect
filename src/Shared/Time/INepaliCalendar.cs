using Ims.Shared.Errors;

namespace Ims.Shared.Time;

public sealed record NepaliCalendarRange(int MinBsYear, int MaxBsYear);

/// <summary>
/// Bikram Sambat conversion backed exclusively by loaded lookup data (Data/bs-calendar.json).
/// Month lengths are never generated or computed.
/// </summary>
public interface INepaliCalendar
{
    NepaliCalendarRange Range { get; }
    string Source { get; }

    BsDate FromGregorian(DateOnly date);
    BsDate FromUtc(DateTimeOffset utc);
    DateOnly ToGregorian(BsDate bs);
    string GetFiscalYear(DateOnly adDate);
    FiscalYear GetFiscalYear(BsDate bsDate);
    FiscalYear GetFiscalYear(DateTimeOffset utc);
    BsDate GetFiscalYearStart(int startBsYear);
    int DaysInMonth(int bsYear, int bsMonth);
}

public static class NepaliCalendarErrors
{
    public static DomainException OutOfRange(BsDate bs, NepaliCalendarRange range) =>
        new(ErrorCodes.BsDateOutOfRange,
            $"BS date {bs} is outside the loaded calendar range {range.MinBsYear}-{range.MaxBsYear}. Update Data/bs-calendar.json with official lookup data.",
            422,
            new Dictionary<string, object?> { ["bsDate"] = bs.ToString(), ["minBsYear"] = range.MinBsYear, ["maxBsYear"] = range.MaxBsYear });

    public static DomainException OutOfRange(DateOnly ad, NepaliCalendarRange range) =>
        new(ErrorCodes.BsDateOutOfRange,
            $"AD date {ad:yyyy-MM-dd} is outside the loaded BS calendar range {range.MinBsYear}-{range.MaxBsYear}.",
            422,
            new Dictionary<string, object?> { ["adDate"] = ad.ToString("yyyy-MM-dd") });
}
