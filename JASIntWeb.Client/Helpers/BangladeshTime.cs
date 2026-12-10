namespace JASIntWeb.Client.Helpers;

/// <summary>
/// Converts timestamps between UTC (PostgreSQL storage) and Bangladesh Standard Time (UTC+06:00).
/// </summary>
public static class BangladeshTime
{
    public static readonly TimeSpan Offset = TimeSpan.FromHours(6);

    public static DateTimeOffset Now => DateTimeOffset.UtcNow.ToOffset(Offset);

    public static DateTimeOffset ToBdt(DateTimeOffset value) => value.ToOffset(Offset);

    public static DateTimeOffset? ToBdt(DateTimeOffset? value) => value?.ToOffset(Offset);

    public static DateTime ToBdtDateTime(DateTimeOffset value) => value.ToOffset(Offset).DateTime;

    public static DateTimeOffset FromBdtLocalToUtc(DateTime localWallClock) =>
        new DateTimeOffset(DateTime.SpecifyKind(localWallClock, DateTimeKind.Unspecified), Offset).ToUniversalTime();

    public static DateTimeOffset TodayStartUtc(DateTimeOffset? utcNow = null)
    {
        var bdNow = (utcNow ?? DateTimeOffset.UtcNow).ToOffset(Offset);
        return new DateTimeOffset(bdNow.Year, bdNow.Month, bdNow.Day, 0, 0, 0, Offset).ToUniversalTime();
    }
}
