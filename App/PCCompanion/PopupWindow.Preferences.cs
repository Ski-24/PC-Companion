using PCCompanion.Watch;
using Panel = PCCompanion.Watch.Panel;

namespace PCCompanion;

// A remote edit selects a PC-issued index, never a device ID, arbitrary
// setting name or path. Rebuild the catalog on the dispatcher before writing.
public partial class PopupWindow
{
    private static RemoteTheme Palette(string name)
    {
        if (!Themes.TryGetValue(name, out var p)) return Palette(Themes.Keys.First());
        static string Hex(Color c) => $"{c.R:X2}{c.G:X2}{c.B:X2}";
        return new(name, Hex(p.Bg), Hex(p.Card), Hex(p.Btn), Hex(p.Text), Hex(p.Good));
    }

    private static Panel Preferences(List<(string Id, string Name)> outputs) =>
        PreferenceCatalog.Build(AppSettings.Current, outputs, Themes.Keys.Select(Palette).ToArray());

    private async Task<bool> ApplyPreference(Choice item, int value, Func<bool> current)
    {
        var outputs = AudioManager.GetRenderDevices();
        return await Dispatcher.InvokeAsync(() =>
        {
            if (!current() || _editMode || _actionInProgress || _audioSwitchInProgress || DisplayBusy ||
                AppSettings.StorageWarning != null || !Preferences(outputs).Items.Contains(item) ||
                value < item.Min || value > item.Max) return false;
            if (value == item.Value) return true;
            var cfg = AppSettings.Current;
            switch (item.Id)
            {
                case "slot1" or "slot2" or "slot3":
                    if (value > outputs.Count) return false;
                    SaveAudioSelection(item.Id[^1] - '0', value - 1, outputs);
                    break;
                case "theme": SetTheme(Themes.Keys.ElementAt(value)); break;
                case "country":
                    if (value == 0) OnPrayerLocationClear();
                    else OnPrayerCountrySelect(PrayerCountryPresets.Countries[value - 1]);
                    break;
                case "city":
                    if (value == 0) OnPrayerCityClear();
                    else OnPrayerCitySelect(PrayerCountryPresets.ForCountry(cfg.Prayer.Country)[value - 1]);
                    break;
                case "method": OnPrayerMethodSelect(PrayerCalcMethods.All[value].Key); break;
                case "clock": ToggleTimeFormat(); break;
                case "online": ToggleOnlineTimes(); break;
                case "iqamaSound": ToggleIqamaSound(); break;
                case "iqamaVolume":
                    SetIqamaVolume(value, preview: false);
                    if (_settingsExpanded) RefreshSettingsPanel();
                    break;
                case "showBrightness": ToggleSlider("Brightness"); break;
                case "showSdr": ToggleSlider("Sdr"); break;
                case "showAutoHdr": ToggleSlider("AutoHdr"); break;
                default: return false;
            }
            // Read through the persisted file. Save failures must not look like
            // successful changes on a phone or Watch.
            AppSettings.Invalidate();
            return Preferences(outputs).Items.Any(c => c.Id == item.Id && c.Value == value);
        });
    }
}
