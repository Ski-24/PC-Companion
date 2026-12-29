using System.Security.Cryptography;
using System.Text.Json;

namespace PCCompanion.Watch;

internal static class PreferenceCatalog
{
    private static string Revision(object data) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(data)))[..24];

    internal static Panel Build(AppSettings s, List<(string Id, string Name)> outputs, RemoteTheme[] themes)
    {
        var p = s.Prayer;
        var choices = new List<Choice>();
        var labels = new Dictionary<string, string[]>();
        void Pick(string id, string label, string[] names, int selected, string? revision = null)
        {
            labels[id] = names;
            choices.Add(new(id, label, Value: selected, Min: 0, Max: names.Length - 1,
                Target: revision ?? Revision(names)));
        }
        void Flag(string id, string label, bool on) =>
            choices.Add(new(id, label, Value: on ? 1 : 0, Min: 0, Max: 1));

        var devices = Revision(new {
            Active = outputs.Select(d => new { d.Id, d.Name }),
            s.Device1Id, s.Device1Label, s.Device2Id, s.Device2Label, s.Device3Id, s.Device3Label
        });
        for (int slot = 1; slot <= 3; slot++)
        {
            string id = AudioManager.SlotId(s, slot), label = AudioManager.SlotLabel(s, slot);
            int found = string.IsNullOrEmpty(id) ? -1 : AudioManager.FindConfiguredDeviceIndex(outputs, id, label);
            var names = new List<string> { "Select…" };
            names.AddRange(outputs.Select(d => d.Name));
            if (found < 0 && id.Length > 0)
            {
                names.Add(string.IsNullOrEmpty(label) ? "Unavailable" : $"Unavailable · {label}");
                found = outputs.Count;
            }
            Pick($"slot{slot}", $"Device {slot}", names.ToArray(), found + 1, devices);
        }
        Pick("theme", "Theme", themes.Select(t => t.Name).ToArray(), Math.Max(0, Array.FindIndex(themes, t => t.Name == s.Theme)));
        var countries = PrayerCountryPresets.Countries.ToList();
        var cities = PrayerCountryPresets.ForCountry(p.Country).ToList();
        string place = Revision(new { p.Country, p.City, p.CalcMethod });
        Pick("country", "Country", ["Select…", .. countries], countries.IndexOf(p.Country) + 1, place);
        Pick("city", "City", ["Select…", .. cities.Select(PrayerCountryPresets.CityLabel)],
            cities.FindIndex(c => c.City == p.City) + 1, place);
        Pick("method", "Calculation method", PrayerCalcMethods.All.Select(m => m.Name).ToArray(),
            PrayerCalcMethods.IndexOf(p.CalcMethod), place);
        Pick("clock", "Time format", ["12-hour", "24-hour"], p.Use24Hour ? 1 : 0);
        Flag("online", "Online times (Qatar)", p.UseOnlineTimes);
        Flag("iqamaSound", PrayerAlarm.CardEnabled(s) ? "Iqama sound" : "Iqama sound (card hidden)", p.PlayIqamaSound);
        choices.Add(new("iqamaVolume", "Iqama volume", Value: (int)Math.Round(p.IqamaVolume * 100), Min: 0, Max: 100));
        Flag("showBrightness", "Display brightness slider", s.BrightnessSliderEnabled);
        Flag("showSdr", "SDR slider", s.SdrSliderEnabled);
        Flag("showAutoHdr", "Auto HDR", s.AutoHdrEnabled);
        return new(choices.ToArray(), Options: labels, Themes: themes);
    }
}
