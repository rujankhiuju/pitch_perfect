using System.Globalization;
using System.Text;

namespace Ims.Shared.Pagination;

/// <summary>Opaque pagination cursor for change feeds: "{utc-ticks}:{guid}". Ticks preserve PostgreSQL microsecond precision.</summary>
public static class SyncCursor
{
    public static string Encode(DateTimeOffset updatedAtUtc, Guid id)
    {
        var raw = $"{updatedAtUtc.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture)}:{id:N}";
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(raw)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    public static bool TryDecode(string? cursor, out DateTimeOffset updatedAtUtc, out Guid id)
    {
        updatedAtUtc = default;
        id = Guid.Empty;
        if (string.IsNullOrWhiteSpace(cursor)) return false;
        try
        {
            var padded = cursor.Replace('-', '+').Replace('_', '/');
            padded = padded.PadRight(padded.Length + ((4 - padded.Length % 4) % 4), '=');
            var raw = Encoding.UTF8.GetString(Convert.FromBase64String(padded));
            var parts = raw.Split(':');
            if (parts.Length != 2) return false;
            if (!long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var ticks)) return false;
            if (!Guid.TryParseExact(parts[1], "N", out var parsedId)) return false;
            if (ticks < DateTimeOffset.MinValue.UtcTicks || ticks > DateTimeOffset.MaxValue.UtcTicks) return false;
            updatedAtUtc = new DateTimeOffset(ticks, TimeSpan.Zero);
            id = parsedId;
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
