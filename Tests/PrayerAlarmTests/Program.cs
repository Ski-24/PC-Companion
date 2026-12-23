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

Console.WriteLine($"{passed} prayer alarm tests passed.");
