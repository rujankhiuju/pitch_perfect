using Ims.Modules.Tax;
using Ims.Shared.Errors;
using Ims.Shared.Time;

namespace Ims.UnitTests;

public sealed class CalendarAndTimeTests
{
    private static string CalendarPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "Api", "Data", "bs-calendar.json");
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Could not locate src/Api/Data/bs-calendar.json from test output directory.");
    }

    private static JsonNepaliCalendar Calendar() => new(CalendarPath());

    [Fact]
    public void AnchorDate_MapsToFirstDayOfFirstLoadedYear()
    {
        var cal = Calendar();
        var bs = cal.FromGregorian(new DateOnly(1943, 4, 14));
        Assert.Equal(new BsDate(2000, 1, 1), bs);
        Assert.Equal("2000.01.01", bs.ToString());
        Assert.Equal(new DateOnly(1943, 4, 14), cal.ToGregorian(new BsDate(2000, 1, 1)));
    }

    [Fact]
    public void KnownDate_2026_12_16_Is_2083_09_01()
    {
        var cal = Calendar();
        Assert.Equal(new BsDate(2083, 9, 1), cal.FromGregorian(new DateOnly(2026, 12, 16)));
        Assert.Equal("2083.09.01", cal.FromGregorian(new DateOnly(2026, 12, 16)).ToString());
        Assert.Equal(new DateOnly(2026, 12, 16), cal.ToGregorian(new BsDate(2083, 9, 1)));
        // 2026-12-16T18:30Z is 2026-12-17 00:15 in Kathmandu (UTC+05:45).
        Assert.Equal(new BsDate(2083, 9, 2), cal.FromUtc(new DateTimeOffset(2026, 12, 16, 18, 30, 0, TimeSpan.Zero)));
        Assert.Equal(new BsDate(2083, 9, 1), cal.FromUtc(new DateTimeOffset(2026, 12, 16, 18, 14, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void RoundTrip_EveryDayInLoadedRange_IsConsistentWithLookupMonthLengths()
    {
        var cal = Calendar();
        var min = cal.Range.MinBsYear;
        var max = cal.Range.MaxBsYear;
        Assert.Equal(2000, min);
        Assert.Equal(2090, max);
        for (var year = min; year <= max; year++)
        {
            var daysInYear = 0;
            for (var month = 1; month <= 12; month++)
            {
                var length = cal.DaysInMonth(year, month);
                Assert.InRange(length, 28, 32);
                daysInYear += length;
                var first = new BsDate(year, month, 1);
                var adFirst = cal.ToGregorian(first);
                Assert.Equal(first, cal.FromGregorian(adFirst));
                var last = new BsDate(year, month, length);
                Assert.Equal(last, cal.FromGregorian(cal.ToGregorian(last)));
            }
            // BS year lengths in the lookup must be 365 or 366 days.
            Assert.InRange(daysInYear, 365, 366);
        }
    }

    [Fact]
    public void GregorianConversion_IsConsecutiveAcrossYearBoundaries()
    {
        var cal = Calendar();
        var start = cal.ToGregorian(new BsDate(2082, 12, 1));
        var previous = DateOnly.MinValue;
        var bsDay = new BsDate(2082, 12, 1);
        for (var i = 0; i < 400; i++)
        {
            var ad = cal.ToGregorian(bsDay);
            if (i > 0) Assert.Equal(previous.AddDays(1), ad);
            Assert.Equal(bsDay, cal.FromGregorian(ad));
            previous = ad;
            bsDay = cal.FromGregorian(cal.ToGregorian(bsDay).AddDays(1));
        }
    }

    [Fact]
    public void FiscalYear_StartsOnFirstShrawan_AndUsesYyyySlashYyy()
    {
        var cal = Calendar();
        Assert.Equal("2082/083", cal.GetFiscalYear(cal.ToGregorian(new BsDate(2082, 4, 1))).ToString());
        Assert.Equal(new FiscalYear(2082), cal.GetFiscalYear(new BsDate(2082, 4, 1)));
        // Last day of Ashadh (month 3) belongs to the previous fiscal year.
        var drawer = cal.DaysInMonth(2082, 3);
        Assert.Equal(new FiscalYear(2081), cal.GetFiscalYear(new BsDate(2082, 3, drawer)));
        Assert.Equal("2081/082", new FiscalYear(2081).ToString());
        Assert.Equal("2083/084", new FiscalYear(2083).ToString());
        // Months 1-3 of the minimum loaded BS year still derive a fiscal year without requiring the prior year in the lookup.
        Assert.Equal(new FiscalYear(1999), cal.GetFiscalYear(new BsDate(2000, 1, 1)));
        Assert.Equal("1999/000", new FiscalYear(1999).ToString());
    }

    [Fact]
    public void OutOfRangeDates_FailWithClearDomainError()
    {
        var cal = Calendar();
        var tooEarly = Assert.Throws<DomainException>(() => cal.FromGregorian(new DateOnly(1943, 4, 13)));
        Assert.Equal(ErrorCodes.BsDateOutOfRange, tooEarly.Code);
        Assert.Equal(422, tooEarly.StatusCode);
        Assert.Contains("range", tooEarly.Message, StringComparison.OrdinalIgnoreCase);

        var tooLate = Assert.Throws<DomainException>(() => cal.FromGregorian(new DateOnly(2100, 1, 1)));
        Assert.Equal(ErrorCodes.BsDateOutOfRange, tooLate.Code);

        var yearOut = Assert.Throws<DomainException>(() => cal.ToGregorian(new BsDate(1999, 12, 1)));
        Assert.Equal(ErrorCodes.BsDateOutOfRange, yearOut.Code);

        var maxDay = cal.DaysInMonth(2082, 1);
        var badDay = Assert.Throws<DomainException>(() => cal.ToGregorian(new BsDate(2082, 1, maxDay + 1)));
        Assert.Equal(ErrorCodes.InvalidBsDate, badDay.Code);

        var badMonth = Assert.Throws<DomainException>(() => cal.ToGregorian(new BsDate(2082, 13, 1)));
        Assert.Equal(ErrorCodes.InvalidBsDate, badMonth.Code);
    }

    [Fact]
    public void CalendarFile_IsMarkedUnverifiedAndMonthLengthsComeOnlyFromLookup()
    {
        var cal = Calendar();
        Assert.False(cal.VerifiedAgainstOfficial);
        Assert.Contains("nepali-date-converter", cal.Source, StringComparison.OrdinalIgnoreCase);
        // Constructing with a missing file must fail loudly rather than fall back to generated data.
        Assert.Throws<InvalidOperationException>(() => new JsonNepaliCalendar(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json")));
    }

    [Fact]
    public void BsDateFormatAndParse_EnforceCanonicalForm()
    {
        var date = new BsDate(2083, 9, 1);
        Assert.Equal("2083.09.01", date.ToString());
        Assert.True(BsDate.TryParse("2083.09.01", out var parsed));
        Assert.Equal(date, parsed);
        Assert.False(BsDate.TryParse("2083-09-01", out _));
        Assert.False(BsDate.TryParse("2083.9.1", out _));
        Assert.False(BsDate.TryParse("2083.13.01", out _));
        var ex = Assert.Throws<DomainException>(() => BsDate.Parse("bad"));
        Assert.Equal(ErrorCodes.InvalidBsDate, ex.Code);
        Assert.True(new BsDate(2082, 4, 1) > new BsDate(2082, 3, 32));
    }

    [Fact]
    public void NepalTime_IsUtcPlusFiveFortyFive()
    {
        var utc = new DateTimeOffset(2026, 1, 1, 18, 15, 0, TimeSpan.Zero);
        var ktm = NepalTime.ToKathmandu(utc);
        Assert.Equal(TimeSpan.FromMinutes(345), ktm.Offset);
        Assert.Equal(new DateOnly(2026, 1, 2), NepalTime.ToKathmanduDate(utc));
    }
}
