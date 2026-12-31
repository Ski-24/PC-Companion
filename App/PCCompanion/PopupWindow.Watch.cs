using Panel = PCCompanion.Watch.Panel;
using PCCompanion.Watch;

namespace PCCompanion;

// Keep UI-owned selections on the dispatcher. DDC, media and
// window enumeration run on the requesting worker, only for the visible page.
public partial class PopupWindow : IPanelSource
{
    private int _watchDisplayRevision;
    private bool DisplayBusy => _rotatingSecondary || _brightnessSetInProgress || _sdrSetInProgress ||
        _hdrToggleInProgress || _brightnessCapturing || _sdrCapturing || _dimCapturing;

    async Task<Panel> IPanelSource.Read(string page)
    {
        var panel = await ReadPage(page);
        return await Dispatcher.InvokeAsync(() =>
        {
            bool enabled = PrayerAlarm.Volume(AppSettings.Current) > 0;
            var times = enabled && _prayerModule != null
                ? _prayerModule.UpcomingIqamas().Select(p => new IqamaTime(p.Name, p.At, p.Calculated)).ToArray()
                : Array.Empty<IqamaTime>();
            var s = AppSettings.Current;
            return panel with { Iqama = new(enabled, times), Theme = Palette(s.Theme), Use24Hour = s.Prayer.Use24Hour };
        });
    }

    private async Task<Panel> ReadPage(string page)
    {
        if (page == "settings")
        {
            var outputs = AudioManager.GetRenderDevices();
            return await Dispatcher.InvokeAsync(() => Preferences(outputs));
        }
        if (page == "display") return await WatchDisplay();
        if (page == "windows") return WatchWindows();

        var video = await PlayerFocus.Choices();
        var media = await MediaSession.Choices();
        var output = AudioManager.GetCurrentDefaultId();
        return await Dispatcher.InvokeAsync(() =>
        {
            var settings = AppSettings.Current;
            List<Choice> items = [.. media, .. video];
            if (AudioManager.ConfiguredSlots(settings).Count >= 2 && !_audioSwitchInProgress)
                items.Add(new("cycle", "Switch output", Binding: output));
            return new Panel(items.ToArray(), Prayer: _latestPrayerStatus, Countdown: _latestPrayerCountdown);
        });
    }

    private async Task<Panel> WatchDisplay()
    {
        var (id, revision) = await Dispatcher.InvokeAsync(() => (_display?.Id, _watchDisplayRevision));
        var monitors = HdrDetector.GetMonitors();
        var monitor = monitors.Find(m => m.Id == id);
        string binding = revision.ToString();
        var items = monitors.Where(m => m.CanAddress)
            .Select((m, i) => new Choice($"display.{i}", m.Label, m.Id == id, Target: m.Id, Binding: binding)).ToList();
        if (monitor is not { CanAddress: true }) return new(items.ToArray(), monitor?.Label);
        var hdr = HdrDetector.GetAdvancedColorState(monitor);
        var auto = hdr.Enabled ? AutoHdrService.GetState() : AutoHdrService.State.Unknown;
        int brightness = BrightnessService.Get(monitor);
        return await Dispatcher.InvokeAsync(() =>
        {
            if (revision != _watchDisplayRevision || _display?.Id != id || DisplayBusy)
                return new Panel([], monitor.Label);
            var settings = AppSettings.Current;
            if (hdr.Supported) items.Add(new("hdr", "HDR", hdr.Enabled, Target: id, Binding: binding));
            if (hdr.Enabled && settings.AutoHdrEnabled && auto != AutoHdrService.State.Unknown)
                items.Add(new("autoHdr", "Global Auto HDR", auto == AutoHdrService.State.On, Target: id, Binding: binding));
            if (hdr.Enabled && settings.SdrSliderEnabled && HdrSliderService.IsSupported)
                items.Add(new("sdr", "SDR balance", null, (int)Math.Round(ClampSdr(settings.GetSdrBrightness(id)) * 10),
                    (int)(MinSdrBrightness * 10), 60, id, binding));
            if (settings.BrightnessSliderEnabled)
            {
                if (brightness >= 0)
                    items.Add(new("brightness", "Brightness", null, brightness, 0, 100, id, binding));
                if (CanDim(hdr.Enabled, brightness))
                    items.Add(new("dim", "Dim", null, SelectedDimLevel, 0, 100, id, binding));
            }
            return new Panel(items.ToArray(), monitor.Label);
        });
    }

    private static Panel WatchWindows()
    {
        List<Choice> items = [];
        var batch = AppWindowMover.GetAllSnapshot();
        if (batch.Destination is { } destination && batch.WindowCount > 0)
            items.Add(new(batch.BringBack ? "returnAll" : "moveAll", batch.BringBack ? "Bring back" : "Move all",
                Target: destination.Id, Binding: batch.Source?.Id));
        foreach (bool back in new[] { false, true })
        {
            var route = AppWindowMover.GetSnapshot(back);
            if (route.Destination == null) continue;
            int i = 0;
            foreach (var app in route.Apps.Take(16))
                items.Add(new((back ? "return." : "move.") + i++,
                    $"{app.Name} → {route.Destination.Label}", Target: route.Destination.Id, Binding: app.Executable));
        }
        return new(items.ToArray(), batch.Destination?.Label);
    }

    async Task<bool> IPanelSource.Apply(Choice item, int? value, Func<bool> current)
    {
        if (item.Id is "slot1" or "slot2" or "slot3" or "theme" or "country" or "city" or "method" or
            "clock" or "online" or "iqamaSound" or "iqamaVolume" or "showBrightness" or "showSdr" or "showAutoHdr")
            return value is int level && await ApplyPreference(item, level, current);
        if (item.Id is "videoUp" or "videoDown") return await PlayerFocus.Apply(item, current);
        if (item.Id is "play" or "pause" or "previous" or "next" or "seekBack" or "seekForward") return await MediaSession.Apply(item, current);
        if (!current()) return false;
        if (item.Id is "moveAll" or "returnAll" || item.Id.StartsWith("move.") || item.Id.StartsWith("return."))
            return await WatchMove(item, current);

        return await Dispatcher.InvokeAsync(async () =>
        {
            if (!current() || _actionInProgress || _editMode) return false;
            var settings = AppSettings.Current;
            switch (item.Id)
            {
                case "cycle" when !_audioSwitchInProgress && AudioManager.ConfiguredSlots(settings).Count >= 2:
                    if (AudioManager.GetCurrentDefaultId() != item.Binding) return false;
                    await DoSwitchAudio();
                    return AudioManager.GetCurrentDefaultId() != item.Binding;
            }
            if (DisplayBusy || item.Binding != _watchDisplayRevision.ToString()) return false;
            if (item.Id.StartsWith("display.", StringComparison.Ordinal))
            {
                if (item.On != false || item.Target == null ||
                    !_monitors.Any(m => m.CanAddress && m.Id == item.Target)) return false;
                SelectDisplay(item.Target);
                return _display?.Id == item.Target;
            }
            if (_display is not { CanAddress: true } display || display.Id != item.Target) return false;
            switch (item.Id)
            {
                case "hdr" when HdrDetector.IsEnabled(display) == item.On: await DoToggleHdr(); break;
                case "autoHdr" when settings.AutoHdrEnabled: await DoToggleAutoHdr(item.On); break;
                case "brightness" when settings.BrightnessSliderEnabled: await ApplyBrightnessValue(value!.Value); break;
                case "sdr" when settings.SdrSliderEnabled: await ApplySdrValue(value!.Value / 10.0); break;
                case "dim" when settings.BrightnessSliderEnabled && SelectedDimLevel == item.Value &&
                    CanDim(HdrDetector.IsEnabled(display), _lastKnownBrightness ?? -1):
                    ApplyDimValue(value!.Value);
                    break;
                default: return false;
            }
            // The popup's existing queues perform hardware operations off-thread.
            // Wait for their completion before offering the next write.
            while ((_brightnessSetInProgress || _sdrSetInProgress) && current())
                await Task.Delay(20);
            return _display?.Id == item.Target && current() &&
                (item.Id != "brightness" || _failedBrightnessId != item.Target);
        }).Task.Unwrap();
    }

    private async Task<bool> WatchMove(Choice item, Func<bool> current)
    {
        bool batch = item.Id is "moveAll" or "returnAll";
        var all = batch ? AppWindowMover.GetAllSnapshot() : null;
        var route = batch ? null : AppWindowMover.GetSnapshot(item.Id.StartsWith("return."));
        return await Dispatcher.InvokeAsync(async () =>
        {
            if (_editMode || _movingApp || !current()) return false;
            if (all != null)
            {
                if (all.Destination?.Id != item.Target || all.BringBack != (item.Id == "returnAll")) return false;
                _batch = all;
                return await MoveBatchAsync();
            }
            if (route?.Destination is not { } dest || dest.Id != item.Target ||
                !route.Apps.Any(a => a.Executable == item.Binding)) return false;
            _movingApp = true;
            try { return (await AppWindowMover.MoveAsync(item.Binding!, dest, route.Source)).Moved > 0; }
            finally { _movingApp = false; RefreshBatch(); }
        }).Task.Unwrap();
    }
}
