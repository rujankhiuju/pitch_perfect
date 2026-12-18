using System.Text.RegularExpressions;

namespace Ims.Shared.Documents;

/// <summary>
/// Document numbers are unique per (org, branch, series, fiscal_year).
/// Canonical display format: {SERIES}-{FY_START}-{FY_END2}-{SEQ:000000}, e.g. INV-2082-083-000001.
/// </summary>
public static partial class DocumentNumberFormatter
{
    public const long MaxSequence = 9_999_999_999L;

    [GeneratedRegex("^[A-Z0-9]{1,10}$", RegexOptions.CultureInvariant)]
    private static partial Regex SeriesRegex();

    public static bool IsValidSeries(string? series) => !string.IsNullOrEmpty(series) && SeriesRegex().IsMatch(series);

    public static string NormalizeSeries(string? series, string fallback = "INV")
    {
        var normalized = string.IsNullOrWhiteSpace(series) ? fallback : series.Trim().ToUpperInvariant();
        return IsValidSeries(normalized) ? normalized : fallback;
    }

    public static string Format(string series, string fiscalYear, long sequence)
    {
        // fiscalYear is formatted YYYY/YYY by FiscalYear.ToString().
        var slash = fiscalYear.IndexOf('/');
        var start = slash > 0 ? fiscalYear[..slash] : fiscalYear;
        var end = slash > 0 ? fiscalYear[(slash + 1)..] : string.Empty;
        return $"{series}-{start}-{end}-{sequence.ToString("D6", System.Globalization.CultureInfo.InvariantCulture)}";
    }

    public static bool TryParse(string? documentNumber, out string series, out string fiscalYear, out long sequence)
    {
        series = string.Empty;
        fiscalYear = string.Empty;
        sequence = 0;
        if (string.IsNullOrWhiteSpace(documentNumber)) return false;
        var parts = documentNumber.Split('-');
        if (parts.Length != 4) return false;
        if (!IsValidSeries(parts[0])) return false;
        if (parts[1].Length != 4 || parts[2].Length != 3) return false;
        if (!long.TryParse(parts[3], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var seq) || seq < 1)
            return false;
        series = parts[0];
        fiscalYear = $"{parts[1]}/{parts[2]}";
        sequence = seq;
        return true;
    }
}
