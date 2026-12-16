namespace AuthDemo.Services;

public static class PharmacyReportQueryHelper
{
    public const string DefaultTimeZoneId = "Asia/Kolkata";

    public static TimeZoneInfo ResolveTimeZone(string? tzId = null)
    {
        var id = string.IsNullOrWhiteSpace(tzId) ? DefaultTimeZoneId : tzId.Trim();
        return TimeZoneInfo.TryFindSystemTimeZoneById(id, out var tz) ? tz : TimeZoneInfo.Utc;
    }

    public static (DateTime StartUtc, DateTime ExclusiveEndUtc) ToUtcRange(
        DateTime fromDate,
        DateTime toDate,
        TimeZoneInfo? tz = null)
    {
        var zone = tz ?? ResolveTimeZone();
        var startLocal = DateTime.SpecifyKind(fromDate.Date, DateTimeKind.Unspecified);
        var endLocal = DateTime.SpecifyKind(toDate.Date.AddDays(1), DateTimeKind.Unspecified);
        return (
            TimeZoneInfo.ConvertTimeToUtc(startLocal, zone),
            TimeZoneInfo.ConvertTimeToUtc(endLocal, zone));
    }

    public static DateTime TodayInTimeZone(TimeZoneInfo? tz = null)
    {
        var zone = tz ?? ResolveTimeZone();
        return TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone).Date;
    }
}
