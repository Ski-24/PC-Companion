using PCCompanion;

// Exercise the shared preview and alarm policy entirely in memory, without timers,
// network requests, audio hardware, or the user's settings file.
int passed = 0;
void Check(string name, bool condition)
{
    if (!condition) throw new Exception($"FAIL {name}");
    Console.WriteLine($"PASS {name}");
    passed++;
}

var settings = new AppSettings();
var prayer = settings.Prayer;
var card = settings.Cards.Single(c => c.Id == "Prayer");
Check("new install is silent", PrayerAlarm.Volume(settings) == 0);
prayer.PlayIqamaSound = true;
prayer.IqamaVolume = 0.25;
Check("enabled card uses chosen volume", PrayerAlarm.Volume(settings) == 0.25f);
card.Visible = false;
Check("hiding the card mutes sound", PrayerAlarm.Volume(settings) == 0);
settings.Cards.Remove(card);
Check("missing card stays silent", PrayerAlarm.Volume(settings) == 0);
settings.Cards.Add(card);
card.Visible = true;
Check("re-adding preserves the preference", PrayerAlarm.Volume(settings) == 0.25f);
prayer.City = "";
Check("unset location cannot sound", PrayerAlarm.Volume(settings) == 0);
prayer.City = "Doha";
prayer.IqamaVolume = 0;
Check("zero volume stays silent", PrayerAlarm.Volume(settings) == 0);
prayer.IqamaVolume = 0.5;
prayer.PlayIqamaSound = false;
Check("disabling sound takes effect immediately", PrayerAlarm.Volume(settings) == 0);

var day = new PrayerDailyData
{
    Prayers = [
        new PrayerEntry { Name = "Fajr", Iqama = "05:10" },
        new PrayerEntry { Name = "Dhuhr", Iqama = "12:15" },
    ],
};
var at = new DateTime(2026, 1, 10, 12, 15, 0);
var before = at.AddSeconds(-15);
var after = at.AddSeconds(15);
Check("alarm at exact boundary", PrayerAlarm.DuePrayer(day, before, at)?.Name == "Dhuhr");
Check("alarm between ticks", PrayerAlarm.DuePrayer(day, before, after)?.Name == "Dhuhr");
Check("no repeat or replay after re-enabling", PrayerAlarm.DuePrayer(day, at, after) is null);
Check("sleep does not replay an old alarm", PrayerAlarm.DuePrayer(day, before, at.AddHours(1)) is null);
Check("waking during current prayer skips earlier ones",
    PrayerAlarm.DuePrayer(day, at.Date.AddHours(5), after)?.Name == "Dhuhr");
Check("date rollover does not replay past alarms", PrayerAlarm.DuePrayer(day, before.AddDays(-1), after) is null);

var zone = TimeZoneInfo.CreateCustomTimeZone("Fixture", TimeSpan.FromHours(3), "Fixture", "Fixture");
day.Date = "2026-01-10";
var tomorrow = new PrayerDailyData { Date = "2026-01-11", Prayers = [
    new() { Name = "Fajr", Iqama = "05:10" }, new() { Name = "Invalid", Iqama = "unknown" }
] };
var reference = new DateTimeOffset(2026, 1, 10, 8, 0, 0, TimeSpan.Zero);
var upcoming = PrayerAlarm.Upcoming(reference, zone, null, day, day, tomorrow).ToArray();
Check("Watch schedule skips past, missing, invalid and duplicate entries", upcoming.Length == 2);
Check("Watch and Windows use the same prayer location", upcoming[0].Name == "Dhuhr" &&
    upcoming[0].At == reference.AddMinutes(75).ToUnixTimeSeconds());
Check("Watch receives tomorrow's local prayer across midnight", upcoming[1].At == reference.AddMinutes(1090).ToUnixTimeSeconds());
Check("no replay at the boundary", !PrayerAlarm.Upcoming(reference.AddMinutes(75), zone, day).Any());

var start = new DateOnly(2026, 12, 29);
var midnight = new DateTimeOffset(2026, 12, 29, 0, 0, 0, zone.BaseUtcOffset);
PrayerDailyData Fixture(DateOnly date) => new()
{
    Date = date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
    Source = "calculated",
    Prayers = new[] { "05:10", "12:15", "15:30", "17:10", "19:45" }.Select((string time, int i) =>
        new PrayerEntry { Name = i == 0 ? "Fajr" : $"Prayer{i}", Iqama = time }).ToList()
};
var official = Fixture(start);
official.Source = "MOI Qatar";
official.Prayers[0].Iqama = "05:22";
var days = PrayerAlarm.Schedule(start, official, Fixture);
var offline = PrayerAlarm.Upcoming(midnight, zone, days).ToArray();
Check("today uses the published time plus offset", !offline[0].Calculated &&
    offline[0].At == midnight.AddMinutes(322).ToUnixTimeSeconds());
Check("tomorrow's Fajr is calculated for the next local date", offline[5].Calculated &&
    offline[5].Name == "Fajr" && offline[5].At == midnight.AddDays(1).AddMinutes(310).ToUnixTimeSeconds());
Check("12 local days span New Year", offline.Length == 60 && days[^1].Date == "2027-01-09");
Check("stale data cannot replay during rollover", PrayerAlarm.Upcoming(midnight.AddDays(1), zone, days).Count() == 55);
var tomorrowOfficial = Fixture(start.AddDays(1));
tomorrowOfficial.Source = "MOI Qatar";
tomorrowOfficial.Prayers[0].Iqama = "05:20";
var updated = PrayerAlarm.Upcoming(midnight.AddDays(1), zone,
    PrayerAlarm.Schedule(start.AddDays(1), tomorrowOfficial, Fixture)).ToArray();
Check("refresh replaces the forecast with official Fajr", updated.Length == 60 &&
    updated[0].At == midnight.AddDays(1).AddMinutes(320).ToUnixTimeSeconds() &&
    !updated.Any(x => x.At == offline[5].At));

Console.WriteLine($"{passed} prayer alarm tests passed.");
