using PCCompanion.Watch;
using PCCompanion;

int passed = 0;
void Check(string name, bool condition)
{
    if (!condition) throw new Exception($"FAIL {name}");
    Console.WriteLine($"PASS {name}");
    passed++;
}

string file = Path.Combine(AppPaths.Config, "settings.json");
try
{
    var before = AppSettings.Current;
    Check("Watch remote defaults off", before.WatchNetwork == "");
    AppSettings.SetWatchNetwork("test adapter");
    before.Theme = "Purple";
    before.Device1Id = "old headphones";
    before.Prayer.City = "Old city";
    before.Prayer.PlayIqamaSound = true;
    before.Cards.Single(c => c.Id == "Prayer").Visible = false;
    before.Save();
    AppSettings.Invalidate();
    var loaded = AppSettings.Current;
    Check("Watch opt-in persists", loaded.WatchNetwork == "test adapter");
    Check("normal settings survive reload", loaded.Prayer.City == "Old city" &&
        loaded.Prayer.PlayIqamaSound && !loaded.Cards.Single(c => c.Id == "Prayer").Visible);

    before.Cards.Single(c => c.Id == "Prayer").Visible = true;
    before.SaveIfCurrent();
    AppSettings.Invalidate();
    Check("late device update cannot bring a hidden card back", !AppSettings.Current.Cards.Single(c => c.Id == "Prayer").Visible);
    AppSettings.Current.Device2Id = "new headphones";
    AppSettings.Current.SaveIfCurrent();
    AppSettings.Invalidate();
    Check("current audio repair persists", AppSettings.Current.Device2Id == "new headphones");

    AppSettings.SetWatchNetwork("");
    loaded.Save();
    AppSettings.Invalidate();
    Check("late saves cannot re-enable remote", AppSettings.Current.WatchNetwork == "");
    AppSettings.SetWatchNetwork("test adapter");

    int resets = 0;
    AppSettings? observed = null;
    AppSettings.ResetCompleted += () => { resets++; observed = AppSettings.Current; };
    AppSettings.Reset();
    Check("reset disables Watch remote", AppSettings.Current.WatchNetwork == "");
    Check("reset callback sees fresh prayer and theme settings",
        resets == 1 && observed == AppSettings.Current && observed.Theme == "Ocean" &&
        observed.Prayer.City == "Doha" && !observed.Prayer.PlayIqamaSound);
    loaded.Save();
    AppSettings.Invalidate();
    Check("an old background save cannot undo a reset",
        AppSettings.Current.Device1Id == "" && AppSettings.Current.Prayer.City == "Doha");

    var settings = AppSettings.Current;
    settings.Prayer.IqamaVolume = 0.8;
    settings.Prayer.Use24Hour = true;
    settings.BrightnessSliderEnabled = false;
    settings.SdrSliderEnabled = true;
    settings.AutoHdrEnabled = true;
    List<(string Id, string Name)> outputs = [("private-A", "Output A"), ("private-B", "Output B")];
    RemoteTheme[] colors = [new("Ocean", "000000", "000000", "AAAAAA", "FFFFFF", "23FFFF")];
    Panel ReadSettings() => PreferenceCatalog.Build(settings, outputs, colors);
    Choice Field(string id) => ReadSettings().Items.Single(c => c.Id == id);
    Check("all PC preferences, no network administration", ReadSettings().Items.Length == 14 &&
        ReadSettings().Items.All(c => c.Value >= c.Min && c.Value <= c.Max));
    Check("display flags reflect the PC", Field("showBrightness").Value == 0 &&
        Field("showSdr").Value == 1 && Field("showAutoHdr").Value == 1);
    Check("theme, prayer clock and Iqama volume", ReadSettings().Options!["theme"][0] == "Ocean" &&
        Field("clock").Value == 1 && Field("iqamaVolume").Value == 80);
    var city = Field("city");
    PrayerCountryPresets.Apply(PrayerCountryPresets.ForCountry(
        PrayerCountryPresets.Countries.First(c => c != settings.Prayer.Country))[0], settings.Prayer);
    Check("city list follows country and expires old selections", Field("city").Target != city.Target &&
        ReadSettings().Options!["city"][1].Contains(settings.Prayer.City));
    AudioManager.AssignDevice(settings, 1, outputs[0], outputs);
    AudioManager.AssignDevice(settings, 3, outputs[1], outputs);
    AudioManager.AssignDevice(settings, 1, outputs[1], outputs);
    Check("slot swap preserved", Field("slot1").Value == 2 && Field("slot3").Value == 1);
    Check("no endpoint IDs on wire", !System.Text.Json.JsonSerializer.Serialize(ReadSettings()).Contains("private-"));
    var slot = Field("slot1");
    outputs.Reverse();
    Check("endpoint reorder invalidates old selection", slot.Target != Field("slot1").Target);
    outputs.RemoveAt(0);
    Check("unplugged slot retained", ReadSettings().Options!["slot1"].Last().Contains("Unavailable"));
    AudioManager.AssignDevice(settings, 1, ("", ""), outputs);
    Check("clearing one slot leaves others intact", Field("slot1").Value == 0 && Field("slot3").Value == 1);

    byte[] bad = "{\"SettingsVersion\":2,\"Theme\":\"Forest\","u8.ToArray();
    File.WriteAllBytes(file, bad);
    AppSettings.Invalidate();
    var recovered = AppSettings.Current;
    recovered.ControllerControlsEnabled = false; // normal startup save
    recovered.Save();
    string archive = Directory.GetFiles(AppPaths.Config, "settings.invalid-*.json").Single();
    Check("damaged input is preserved byte-for-byte through startup saves",
        File.ReadAllBytes(archive).SequenceEqual(bad) &&
        AppSettings.StorageWarning?.Contains(Path.GetFileName(archive)) == true);
    AppSettings.Invalidate();
    Check("replacement settings can be read normally", AppSettings.Current.ControllerControlsEnabled == false);

    File.WriteAllText(file, """{"SettingsVersion":2,"Cards":null}""");
    AppSettings.Invalidate();
    Check("invalid nested settings are backed up separately", AppSettings.Current.Cards.Count > 0 &&
        Directory.GetFiles(AppPaths.Config, "settings.invalid-*.json").Length == 2);

    File.WriteAllText(file, """{"SettingsVersion":2,"Prayer":{"PlayIqamaSound":true}}""");
    AppSettings.Invalidate();
    Check("a missing card list never opts a user into prayer reminders",
        !AppSettings.Current.Cards.Any(c => c.Id == "Prayer" && c.Visible));

    File.WriteAllText(file, """{"Theme":"Forest","Prayer":{"PlayIqamaSound":true}}""");
    AppSettings.Invalidate();
    Check("existing migrations still run", AppSettings.Current.Theme == "Forest" &&
        !AppSettings.Current.Prayer.PlayIqamaSound);

    File.WriteAllText(file, """{"SettingsVersion":2,"Theme":"Purple","Couch":{"Configured":true},"Morning":{"Active":true}}""");
    AppSettings.Invalidate();
    var migrated = AppSettings.Current;
    migrated.Save();
    Check("retired preferences survive a round trip without loading actions",
        migrated.Theme == "Purple" && File.ReadAllText(file).Contains("Configured") &&
        typeof(AppSettings).GetProperty("Morning") == null && typeof(AppSettings).GetProperty("Couch") == null);

    if (OperatingSystem.IsWindows())
    {
        var valid = File.ReadAllBytes(file);
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            AppSettings.Current.Theme = "Light";
            AppSettings.Current.Save();
            bool failed = false;
            try { AppSettings.Reset(); }
            catch (IOException) { failed = true; }
            catch (UnauthorizedAccessException) { failed = true; }
            Check("failed save and reset preserve the original file and skip the callback",
                failed && resets == 1 && File.ReadAllBytes(file).SequenceEqual(valid));
        }
        var stale = AppSettings.Current;
        AppSettings.Invalidate();
        AppSettings fallback;
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None))
            fallback = AppSettings.Current;
        fallback.Save();
        stale.Save();
        Check("transient read failure cannot overwrite valid settings",
            File.ReadAllBytes(file).SequenceEqual(valid));

        File.WriteAllBytes(file, bad);
        AppSettings.Invalidate();
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read))
            fallback = AppSettings.Current;
        fallback.Save();
        Check("failed backup blocks later writes from fallback settings",
            File.ReadAllBytes(file).SequenceEqual(bad) && AppSettings.StorageWarning is not null);
    }
    Check("no interrupted settings writes remain",
        Directory.GetFiles(AppPaths.Config, "*.tmp").Length == 0);
    Console.WriteLine($"{passed} settings tests passed.");
}
finally
{
    if (Directory.Exists(AppPaths.Config))
    {
        foreach (string path in Directory.GetFiles(AppPaths.Config)) File.Delete(path);
        Directory.Delete(AppPaths.Config);
    }
}

// The harness never links the production data paths or logger.
namespace PCCompanion
{
    static class AppPaths
    {
        public static readonly string Config = Path.Combine(AppContext.BaseDirectory, $"test-{Guid.NewGuid():N}");
    }

    static class Logger
    {
        public static void Log(string message) { }
    }
}
