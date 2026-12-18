using System.Globalization;

namespace Ims.Shared.Serialization;

public static class CanonicalTime
{
    /// <summary>PostgreSQL timestamptz stores microseconds; truncate to microseconds before persistence and hashing.</summary>
    public static DateTimeOffset TruncateToMicroseconds(DateTimeOffset value)
    {
        var utc = value.ToUniversalTime();
        var ticks = utc.Ticks - (utc.Ticks % 10);
        return new DateTimeOffset(ticks, TimeSpan.Zero);
    }

    public static string FormatUtc(DateTimeOffset value) =>
        TruncateToMicroseconds(value).ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture);

    public static string FormatUuid(Guid value) => value.ToString("D");

    public static string FormatNullableUuid(Guid? value) => value.HasValue ? FormatUuid(value.Value) : string.Empty;
}
