namespace StockExchange.HgenPilot;

/// <summary>
/// Nepal share-market calendar for the January 2024 pilot: Sunday-Thursday, 11:00-15:00 NPT
/// (UTC+05:45), excluding only evidence-verified NEPSE closures.
/// </summary>
public static class PilotCalendar
{
    public static readonly TimeSpan NepalOffset = TimeSpan.FromMinutes(345);
    public const string ClosuresVersion = "nepse-verified-closures-2024-v2";

    // January 2024 evidence:
    // - Jan 1 (Mon) traded: Himalayan Times / Khabarhub closing reports.
    // - Jan 11 (Thu) traded: Himalayan Times closing report.
    // - Jan 15 (Mon) closed for Maghe Sankranti: ShareSansar NEPSE closure notice.
    // - Jan 30 (Tue) traded despite Martyrs' Day: OnlineKhabar closing report.
    // Jan 12 (Fri) was a Friday and not a Sun-Thu regular session in 2024; no closure invented.
    public static readonly IReadOnlyDictionary<DateOnly, string> VerifiedClosures =
        new Dictionary<DateOnly, string>
        {
            [new DateOnly(2024, 1, 15)] = "Maghe Sankranti (NEPSE closure)"
        };

    public static bool IsTradingDay(DateOnly localDate) =>
        localDate.DayOfWeek is DayOfWeek.Sunday or DayOfWeek.Monday or DayOfWeek.Tuesday
            or DayOfWeek.Wednesday or DayOfWeek.Thursday
        && !VerifiedClosures.ContainsKey(localDate);

    public static IReadOnlyList<DateOnly> TradingDays(DateOnly start, DateOnly end)
    {
        if (end < start) throw new ArgumentException("Trading month end precedes start.");
        var days = new List<DateOnly>();
        for (var day = start; day <= end; day = day.AddDays(1))
            if (IsTradingDay(day)) days.Add(day);
        return days;
    }

    public static DateTime LocalToUtc(DateOnly date, TimeOnly time)
    {
        var local = date.ToDateTime(time, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, NepalOffset).UtcDateTime;
    }

    public static DateTime SessionStartUtc(DateOnly localDate) =>
        LocalToUtc(localDate, new TimeOnly(11, 0));

    public static DateTime SessionEndUtc(DateOnly localDate) =>
        LocalToUtc(localDate, new TimeOnly(15, 0));

    public static DateTimeOffset ToNepal(DateTime utc) =>
        new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToOffset(NepalOffset);

    public static DateOnly LocalDate(DateTime utc) => DateOnly.FromDateTime(ToNepal(utc).DateTime);

    public static TimeOnly LocalTime(DateTime utc) => TimeOnly.FromDateTime(ToNepal(utc).DateTime);

    public static bool IsWithinSession(DateTime utc)
    {
        var local = ToNepal(utc);
        var date = DateOnly.FromDateTime(local.DateTime);
        var time = TimeOnly.FromDateTime(local.DateTime);
        return IsTradingDay(date) && time >= new TimeOnly(11, 0) && time <= new TimeOnly(15, 0);
    }
}
