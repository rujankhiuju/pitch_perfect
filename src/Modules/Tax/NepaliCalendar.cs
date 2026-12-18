using System.Globalization;
using System.Text.Json;
using Ims.Shared.Errors;
using Ims.Shared.Time;

namespace Ims.Modules.Tax;

public sealed class NepaliCalendarOptions
{
    public string CalendarPath { get; set; } = "Data/bs-calendar.json";
}

public sealed class JsonNepaliCalendar : INepaliCalendar
{
    private readonly Dictionary<int, int[]> _years;
    private readonly Dictionary<int, int> _yearStartOffset;
    private readonly Dictionary<int, int> _yearTotalDays;
    private readonly DateOnly _anchorAd;

    public NepaliCalendarRange Range { get; }
    public string Source { get; }
    public bool VerifiedAgainstOfficial { get; }

    public JsonNepaliCalendar(string path)
    {
        if (!File.Exists(path))
            throw new InvalidOperationException($"BS calendar lookup file not found at '{path}'. Copy Data/bs-calendar.json next to the API or set NepaliCalendar:CalendarPath.");

        using var stream = File.OpenRead(path);
        using var doc = JsonDocument.Parse(stream);
        var root = doc.RootElement;

        Source = root.TryGetProperty("source", out var sourceEl) ? sourceEl.GetString() ?? "unknown" : "unknown";
        VerifiedAgainstOfficial = root.TryGetProperty("verifiedAgainstOfficial", out var verifiedEl) && verifiedEl.ValueKind == JsonValueKind.True;

        var anchorAdText = root.GetProperty("anchorAdDate").GetString()
            ?? throw new InvalidOperationException("bs-calendar.json is missing anchorAdDate.");
        _anchorAd = DateOnly.ParseExact(anchorAdText, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var anchorBsText = root.GetProperty("anchorBsDate").GetString()
            ?? throw new InvalidOperationException("bs-calendar.json is missing anchorBsDate.");
        var anchorBs = BsDate.Parse(anchorBsText);

        var yearsEl = root.GetProperty("years");
        _years = new Dictionary<int, int[]>();
        foreach (var prop in yearsEl.EnumerateObject())
        {
            if (!int.TryParse(prop.Name, NumberStyles.None, CultureInfo.InvariantCulture, out var year))
                throw new InvalidOperationException($"Invalid BS year key '{prop.Name}' in bs-calendar.json.");
            var months = prop.Value.EnumerateArray().Select(m => m.GetInt32()).ToArray();
            if (months.Length != 12)
                throw new InvalidOperationException($"BS year {year} must have 12 month lengths in bs-calendar.json.");
            if (months.Any(m => m < 28 || m > 32))
                throw new InvalidOperationException($"BS year {year} contains an implausible month length in bs-calendar.json.");
            _years[year] = months;
        }

        if (_years.Count == 0)
            throw new InvalidOperationException("bs-calendar.json contains no BS years.");

        var minYear = _years.Keys.Min();
        var maxYear = _years.Keys.Max();
        if (minYear != anchorBs.Year || anchorBs.Month != 1 || anchorBs.Day != 1)
            throw new InvalidOperationException("bs-calendar.json anchor must be the first day of the first loaded BS year (YYYY.01.01).");

        Range = new NepaliCalendarRange(minYear, maxYear);
        _yearStartOffset = new Dictionary<int, int>();
        _yearTotalDays = new Dictionary<int, int>();
        var offset = 0;
        for (var y = minYear; y <= maxYear; y++)
        {
            if (!_years.ContainsKey(y))
                throw new InvalidOperationException($"bs-calendar.json is missing BS year {y}; loaded years must be contiguous.");
            _yearStartOffset[y] = offset;
            var total = 0;
            foreach (var m in _years[y]) total += m;
            _yearTotalDays[y] = total;
            offset += total;
        }
    }

    public BsDate FromGregorian(DateOnly date)
    {
        var minAd = _anchorAd;
        var maxOffset = _yearStartOffset[Range.MaxBsYear] + _yearTotalDays[Range.MaxBsYear] - 1;
        var maxAd = _anchorAd.AddDays(maxOffset);
        if (date < minAd || date > maxAd)
            throw NepaliCalendarErrors.OutOfRange(date, Range);

        var offset = date.DayNumber - _anchorAd.DayNumber;
        // Find BS year with the greatest start offset <= offset.
        var year = Range.MinBsYear;
        for (var y = Range.MinBsYear; y <= Range.MaxBsYear; y++)
        {
            if (_yearStartOffset[y] <= offset) year = y;
            else break;
        }

        var dayOfYear = offset - _yearStartOffset[year];
        var months = _years[year];
        var month = 1;
        while (month <= 12 && dayOfYear >= months[month - 1])
        {
            dayOfYear -= months[month - 1];
            month++;
        }
        return new BsDate(year, month, dayOfYear + 1);
    }

    public BsDate FromUtc(DateTimeOffset utc) => FromGregorian(NepalTime.ToKathmanduDate(utc));

    public DateOnly ToGregorian(BsDate bs)
    {
        if (!_years.TryGetValue(bs.Year, out var months))
            throw NepaliCalendarErrors.OutOfRange(bs, Range);
        if (bs.Month < 1 || bs.Month > 12)
            throw new DomainException(ErrorCodes.InvalidBsDate, $"BS month {bs.Month} is invalid. Expected 1-12.");
        var maxDay = months[bs.Month - 1];
        if (bs.Day < 1 || bs.Day > maxDay)
            throw new DomainException(ErrorCodes.InvalidBsDate, $"BS date {bs} is invalid: month {bs.Month} of {bs.Year} has {maxDay} days.");

        var dayOffset = _yearStartOffset[bs.Year];
        for (var m = 0; m < bs.Month - 1; m++) dayOffset += months[m];
        dayOffset += bs.Day - 1;
        return _anchorAd.AddDays(dayOffset);
    }

    public string GetFiscalYear(DateOnly adDate) => GetFiscalYear(FromGregorian(adDate)).ToString();

    public FiscalYear GetFiscalYear(BsDate bsDate)
    {
        // Validate the BS date against lookup data before deriving its fiscal year.
        _ = ToGregorian(bsDate);
        // Fiscal year starts on 1 Shrawan (BS month 4). Months 1-3 belong to the fiscal year that
        // started in the previous BS year; that boundary is defined by the fiscal-year rule, not by
        // month-length lookup data, so no lookup entry for the previous year is required.
        var startYear = bsDate.Month >= 4 ? bsDate.Year : bsDate.Year - 1;
        return FiscalYear.FromStartYear(startYear);
    }

    public FiscalYear GetFiscalYear(DateTimeOffset utc) => GetFiscalYear(FromUtc(utc));

    public BsDate GetFiscalYearStart(int startBsYear)
    {
        if (!_years.ContainsKey(startBsYear))
            throw NepaliCalendarErrors.OutOfRange(new BsDate(startBsYear, 4, 1), Range);
        return new BsDate(startBsYear, 4, 1);
    }

    public int DaysInMonth(int bsYear, int bsMonth)
    {
        if (!_years.TryGetValue(bsYear, out var months))
            throw NepaliCalendarErrors.OutOfRange(new BsDate(bsYear, bsMonth, 1), Range);
        if (bsMonth < 1 || bsMonth > 12)
            throw new DomainException(ErrorCodes.InvalidBsDate, $"BS month {bsMonth} is invalid. Expected 1-12.");
        return months[bsMonth - 1];
    }
}
