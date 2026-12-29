namespace PCCompanion;

// The Stream Deck countdown runs even with the popup card hidden. Audio follows
// the saved card selection, never the temporary visibility of the popup in Edit.
static class PrayerAlarm
{
    public static bool CardEnabled(AppSettings settings) =>
        settings.Cards.FirstOrDefault(c => c.Id == "Prayer")?.Visible == true;

    public static float Volume(AppSettings settings)
    {
        var p = settings.Prayer;
        if (!CardEnabled(settings) || !p.PlayIqamaSound ||
            string.IsNullOrWhiteSpace(p.Country) || string.IsNullOrWhiteSpace(p.City))
            return 0;

        return (float)Math.Clamp(p.IqamaVolume, 0, 1);
    }

    // Five prayers per date fit in 60 local requests on each Apple device.
    // The official provider supplies today only. Rebuild on rollover or
    // when fresh official times replace the calculated fallback.
    internal const int ScheduleDays = 12;

    internal static PrayerDailyData[] Schedule(DateOnly today, PrayerDailyData current,
        Func<DateOnly, PrayerDailyData> calculate)
    {
        var days = new PrayerDailyData[ScheduleDays];
        days[0] = current;
        for (int i = 1; i < days.Length; i++)
            days[i] = calculate(today.AddDays(i));
        return days;
    }

    // Resolve the provider's local wall times on the PC. The Watch does not
    // calculate prayer times or assume its own time zone matches the PC.
    public static IEnumerable<(string Name, long At, bool Calculated)> Upcoming(DateTimeOffset now, TimeZoneInfo zone,
        params PrayerDailyData?[] days)
    {
        var seen = new HashSet<long>();
        foreach (var day in days)
        {
            if (day == null || !DateOnly.TryParseExact(day.Date, "yyyy-MM-dd",
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var date)) continue;
            foreach (var prayer in day.Prayers)
            {
                if (string.IsNullOrWhiteSpace(prayer.Name) || !TimeOnly.TryParse(prayer.Iqama, out var time)) continue;
                var local = date.ToDateTime(time, DateTimeKind.Unspecified);
                if (zone.IsInvalidTime(local)) continue;
                var utc = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone));
                if (utc <= now || utc > now.AddDays(ScheduleDays + 1) || !seen.Add(utc.ToUnixTimeSeconds())) continue;
                yield return (prayer.Name, utc.ToUnixTimeSeconds(), day.Source == "calculated");
                if (seen.Count >= ScheduleDays * 5) yield break;
            }
        }
    }

    // Only ring for a newly crossed iqama within its own minute. A suspended
    // computer must not replay an alarm from hours earlier when it wakes up.
    public static PrayerEntry? DuePrayer(PrayerDailyData? data, DateTime previous, DateTime now)
    {
        if (data is null || previous.Date != now.Date || previous >= now) return null;
        foreach (var prayer in data.Prayers)
        {
            if (!TimeOnly.TryParse(prayer.Iqama, out var time)) continue;
            var at = now.Date + time.ToTimeSpan();
            if (previous < at && at <= now && now - at < TimeSpan.FromMinutes(1))
                return prayer;
        }
        return null;
    }
}
