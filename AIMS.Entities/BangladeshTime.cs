namespace AIMS.Entities;

/// <summary>
/// The business clock for SmartStock. All audit timestamps remain stored in UTC;
/// business dates and user-facing timestamps are displayed in Bangladesh time (UTC+06:00).
/// Bangladesh does not currently observe daylight-saving time, so this is a fixed offset.
/// </summary>
public static class BangladeshTime
{
    public const string TimeZoneId = "Asia/Dhaka";
    public static readonly TimeSpan UtcOffset = TimeSpan.FromHours(6);
    public static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone(
        TimeZoneId, UtcOffset, "Bangladesh Standard Time", "Bangladesh Standard Time");

    public static DateTime Now => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Zone);

    public static DateTime Today => Now.Date;

    /// <summary>
    /// Converts a UTC timestamp (including DateTime values read from SQL datetime2,
    /// which normally have Unspecified Kind) to Bangladesh wall-clock time.
    /// </summary>
    public static DateTime ToBangladeshTime(this DateTime utcDateTime)
    {
        var utc = utcDateTime.Kind switch
        {
            DateTimeKind.Utc => utcDateTime,
            DateTimeKind.Local => utcDateTime.ToUniversalTime(),
            _ => DateTime.SpecifyKind(utcDateTime, DateTimeKind.Utc)
        };

        return DateTime.SpecifyKind(utc.Add(UtcOffset), DateTimeKind.Unspecified);
    }

    public static DateTime? ToBangladeshTime(this DateTime? utcDateTime) =>
        utcDateTime.HasValue ? utcDateTime.Value.ToBangladeshTime() : null;

    public static DateTimeOffset ToBangladeshTime(this DateTimeOffset utcDateTime) =>
        utcDateTime.ToOffset(UtcOffset);

    public static DateTimeOffset? ToBangladeshTime(this DateTimeOffset? utcDateTime) =>
        utcDateTime.HasValue ? utcDateTime.Value.ToBangladeshTime() : null;
}
