using System.IO;
using System.Text.Json;

namespace PCCompanion;

class CardConfig
{
    public string Id      { get; set; } = "";
    public bool   Visible { get; set; } = true;
}

// Snapshot of the display/audio/gopher state taken right before a scene (Couch /
// Morning) is applied, so toggling the scene off can restore exactly what was there.
class SceneSnapshot
{
    public string DisplayId { get; set; } = "";
    public bool   GopherWasRunning { get; set; }
    public bool   HdrWasOn         { get; set; }
    public bool   AutoHdrWasOn     { get; set; }
    public int    PrevBrightness   { get; set; } = -1;   // -1 = unknown / not captured
    public string PrevAudioId      { get; set; } = "";
}

class CouchModeConfig
{
    // Per-action enable switches
    public bool ToggleGopher         { get; set; } = true;   // turn Gopher360 ON
    public bool ToggleHdr            { get; set; } = true;   // turn HDR OFF
    public bool SetBrightness        { get; set; } = true;   // dim to TargetBrightness
    public bool SwitchAudio          { get; set; } = true;   // switch to TargetAudio*
    public bool SaveStateBeforeApply { get; set; } = true;   // snapshot before applying (needed for restore)

    public int    TargetBrightness   { get; set; } = 20;
    public string TargetAudioId      { get; set; } = "";
    public string TargetAudioLabel   { get; set; } = "";

    public bool Configured { get; set; }                    // user has set this mode up in Settings
    public bool          Active { get; set; }               // currently in Couch Mode
    public SceneSnapshot? Saved { get; set; }               // state to restore on exit
}

// Morning Mode — the wake-up counterpart to Couch Mode. Same toggle/restore model,
// but drives the opposite targets: Gopher OFF, HDR ON, Auto HDR ON, audio → target.
// Brightness is intentionally not managed (DDC brightness can't be written while HDR
// is on, which is exactly the state Morning leaves the display in).
class MorningModeConfig
{
    public bool ManageGopher         { get; set; } = true;   // turn Gopher360 OFF
    public bool ManageHdr            { get; set; } = true;   // turn HDR ON
    public bool ManageAutoHdr        { get; set; } = true;   // turn Auto HDR ON
    public bool SwitchAudio          { get; set; } = true;   // switch to TargetAudio*
    public bool SaveStateBeforeApply { get; set; } = true;   // snapshot before applying (needed for restore)

    public string TargetAudioId      { get; set; } = "";
    public string TargetAudioLabel   { get; set; } = "";

    public bool Configured { get; set; }                    // user has set this mode up in Settings
    public bool          Active { get; set; }               // currently in Morning Mode
    public SceneSnapshot? Saved { get; set; }               // state to restore on exit
}

class AppSettings
{
    // Empty on fresh installs, old settings and reset. No credentials here.
    public string WatchNetwork { get; set; } = "";

    public static void SetWatchNetwork(string network)
    {
        lock (_gate)
        {
            var settings = Current;
            if (settings._readOnly) throw new IOException("Cannot save Watch settings.");
            string previous = settings.WatchNetwork;
            settings.WatchNetwork = network;
            try
            {
                settings.WriteAtomic();
                // A late scene save must not undo an explicit disable.
                settings._loadedGeneration = ++_generation;
            }
            catch { settings.WatchNetwork = previous; throw; }
        }
    }

    public string Device1Id    { get; set; } = "";
    public string Device1Label { get; set; } = "Device 1";
    public string Device2Id    { get; set; } = "";
    public string Device2Label { get; set; } = "Device 2";
    // Optional 3rd audio output. Leave blank for a plain 2-device toggle; set it to make the
    // Audio card / switch cycle through three outputs (Device1 → Device2 → Device3 → …).
    public string Device3Id    { get; set; } = "";
    public string Device3Label { get; set; } = "";
    public string Theme        { get; set; } = "Ocean";
    public double SdrBrightness          { get; set; } = 3.0;
    public string SelectedDisplayId      { get; set; } = "";
    public Dictionary<string, double> DisplaySdrBrightness { get; set; } = new();

    public double GetSdrBrightness(string? displayId) =>
        displayId is not null && DisplaySdrBrightness.TryGetValue(displayId, out double value)
            ? value : SdrBrightness;
    public bool   BrightnessSliderEnabled { get; set; } = true;
    public bool   SdrSliderEnabled        { get; set; } = true;
    public bool   AutoHdrEnabled          { get; set; } = true;
    public bool? ControllerControlsEnabled { get; set; }
    // Read settings from releases with separate controller switches.
    [System.Text.Json.Serialization.JsonPropertyName("DualSenseDpadEnabled")]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool DualSenseDesktopEnabled { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool DualSenseTouchpadEnabled { get; set; }
    public PrayerConfig Prayer            { get; set; } = new();
    public CouchModeConfig Couch          { get; set; } = new();
    public MorningModeConfig Morning      { get; set; } = new();

    // Schema version for one-time settings migrations (see Migrate()). Files written before
    // this existed deserialize to 0, which triggers whatever migrations they haven't had.
    public int SettingsVersion            { get; set; }
    public List<CardConfig> Cards { get; set; } = new()
    {
        new CardConfig { Id = "Gopher",  Visible = true  },
        new CardConfig { Id = "Audio",   Visible = true  },
        new CardConfig { Id = "Display", Visible = true  },
        new CardConfig { Id = "Prayer",  Visible = true  },
        new CardConfig { Id = "MoveApps", Visible = true },
    };

    private static readonly string _path = Path.Combine(AppPaths.Config, "settings.json");
    private static readonly object _gate = new();
    private static AppSettings? _cache;
    // A background audio operation can still hold settings from before a reset
    // or a failed load. Don't let it overwrite the newer or unreadable file.
    private static int _generation;
    private int _loadedGeneration = _generation;
    private bool _readOnly;
    private static string? _backupName;
    public static string? StorageWarning => Current._readOnly
        ? "Could not read or back up settings. Changes will not be saved."
        : _backupName is null ? null : $"Settings recovered with defaults. Previous file saved as {_backupName}.";
    public static event Action? ResetCompleted;

    // Bump when adding a migration in Migrate(). Fresh installs are stamped with this so
    // they never re-run past migrations.
    private const int CurrentSettingsVersion = 2;

    public static AppSettings Current
    {
        get { lock (_gate) return _cache ??= Load(); }
    }

    public static void Invalidate()
    {
        lock (_gate) _cache = null;
    }

    private static AppSettings Defaults() => new() { SettingsVersion = CurrentSettingsVersion };

    public static void Reset()
    {
        lock (_gate)
        {
            if (Current._readOnly)
                throw new IOException("The previous settings could not be read or backed up. Check the Config folder first.");
            var defaults = Defaults();
            defaults.WriteAtomic();
            defaults._loadedGeneration = ++_generation;
            _cache = defaults;
            _backupName = null;
        }
        ResetCompleted?.Invoke();
    }

    private static AppSettings Load()
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(_path));
            var s = doc.RootElement.Deserialize<AppSettings>();
            // Explicit JSON nulls bypass C# property initializers.
            if (s is null || s.Prayer is null || s.Couch is null || s.Morning is null ||
                s.Theme is null || s.DisplaySdrBrightness is null ||
                s.Cards is null || s.Cards.Any(c => c?.Id is null))
                throw new JsonException("Missing required settings.");
            // An older file may contain an alarm preference but no card list.
            // Never infer consent to play from the fresh-install card defaults.
            if (!doc.RootElement.TryGetProperty(nameof(Cards), out _))
                s.Cards.RemoveAll(card => card.Id == "Prayer");
            if (s.Migrate()) s.Save();
            return s;
        }
        catch (FileNotFoundException) { return Defaults(); }
        catch (DirectoryNotFoundException) { return Defaults(); }
        catch (JsonException ex)
        {
            // Preserve the exact input before startup can save controller defaults.
            // File.Replace backs up the damaged destination as part of replacement.
            var backup = $"settings.invalid-{Guid.NewGuid():N}.json";
            try
            {
                var defaults = Defaults();
                defaults.WriteAtomic(Path.Combine(AppPaths.Config, backup));
                defaults._loadedGeneration = ++_generation;
                _backupName = backup;
                Logger.Log($"Settings parse: {ex.Message} Previous file saved as {backup}.");
                return defaults;
            }
            catch (Exception error) { Logger.Log($"Settings recovery: {error.Message}"); }
        }
        catch (Exception ex) { Logger.Log($"Settings load: {ex.Message}"); }

        // A transient read error is not evidence of an empty configuration.
        _generation++;
        var fallback = Defaults();
        fallback._readOnly = true;
        return fallback;
    }

    // One-time, version-gated migrations for an existing settings file. Returns true if
    // anything changed so the caller can persist it. Keep each block idempotent.
    private bool Migrate()
    {
        bool changed = false;

        // v1: the iqama alarm sound shipped enabled-by-default (v1.0.13) and startled people
        // on update. Make it opt-in — silence it once for anyone upgrading. They can turn it
        // back on in Settings → Prayer.
        if (SettingsVersion < 1)
        {
            Prayer.PlayIqamaSound = false;
            changed = true;
        }

        if (SettingsVersion < 2)
        {
            var dualSense = Cards.Find(card => card.Id == "DualSense");
            if (dualSense is not null && !Cards.Any(card => card.Id == "Gopher"))
                dualSense.Id = "Gopher";
            Cards.RemoveAll(card => card.Id == "DualSense");
        }

        if (SettingsVersion < CurrentSettingsVersion)
        {
            SettingsVersion = CurrentSettingsVersion;
            changed = true;
        }
        return changed;
    }

    // An audio switch can finish after the user has changed another card.
    // Never save a stale copy of the entire settings file just to update a device ID.
    public void SaveIfCurrent()
    {
        lock (_gate)
            if (ReferenceEquals(this, _cache)) Save();
    }

    public void Save()
    {
        lock (_gate)
        {
            if (_readOnly || _loadedGeneration != _generation) return;
            try
            {
                WriteAtomic();
                _cache = this;
                Logger.Log($"Settings saved: {Device1Label} / {Device2Label}");
            }
            catch (Exception ex) { Logger.Log($"Settings save: {ex.Message}"); }
        }
    }

    private void WriteAtomic(string? backup = null)
    {
        Directory.CreateDirectory(AppPaths.Config);
        string temp = Path.Combine(AppPaths.Config, $"settings.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(this,
                new JsonSerializerOptions { WriteIndented = true }));
            if (backup is null) File.Move(temp, _path, overwrite: true);
            else File.Replace(temp, _path, backup);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
