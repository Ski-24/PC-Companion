using Panel = PCCompanion.Watch.Panel;
using PCCompanion.Watch;

namespace PCCompanion;

// Keep UI-owned selections and scene state on the dispatcher. DDC, media and
// window enumeration run on the requesting worker, only for the visible page.
public partial class PopupWindow : IPanelSource
{
    private int _watchDisplayRevision;
    private bool DisplayBusy => _brightnessSetInProgress || _sdrSetInProgress || _sceneInProgress ||
        _hdrToggleInProgress || _brightnessCapturing || _sdrCapturing || _dimCapturing;

    async Task<Panel> IPanelSource.Read(string page)
    {
        if (page == "display") return await WatchDisplay();
        if (page == "windows") return WatchWindows();

        var media = await MediaSession.Choices();
        var output = AudioManager.GetCurrentDefaultId();
        return await Dispatcher.InvokeAsync(() =>
        {
            var settings = AppSettings.Current;
            List<Choice> items = [.. media];
            if (AudioManager.ConfiguredSlots(settings).Count >= 2 && !_audioSwitchInProgress)
                items.Add(new("cycle", "Switch output", Binding: output));
            items.Add(new("controller", "Controller to mouse", ControllerControlsEnabled));
            if (settings.Couch.Configured && !_sceneInProgress)
                items.Add(new("couch", "Couch", settings.Couch.Active, Target: settings.SelectedDisplayId));
            if (settings.Morning.Configured && !_sceneInProgress)
                items.Add(new("morning", "Morning", settings.Morning.Active, Target: settings.SelectedDisplayId));
            return new Panel(items.ToArray(), Prayer: _latestPrayerStatus, Countdown: _latestPrayerCountdown);
        });
    }

    private async Task<Panel> WatchDisplay()
    {
        var (id, revision) = await Dispatcher.InvokeAsync(() => (_display?.Id, _watchDisplayRevision));
        if (id == null || HdrDetector.Find(id) is not { CanAddress: true } monitor) return new([]);
        var hdr = HdrDetector.GetAdvancedColorState(monitor);
        var auto = hdr.Enabled ? AutoHdrService.GetState() : AutoHdrService.State.Unknown;
        int brightness = hdr.Enabled ? -1 : BrightnessService.Get(monitor);
        return await Dispatcher.InvokeAsync(() =>
        {
            if (revision != _watchDisplayRevision || _display?.Id != id || DisplayBusy)
                return new Panel([], monitor.Label);
            var settings = AppSettings.Current;
            string binding = revision.ToString();
            List<Choice> items = [];
            if (hdr.Supported) items.Add(new("hdr", "HDR", hdr.Enabled, Target: id, Binding: binding));
            if (hdr.Enabled && settings.AutoHdrEnabled && auto != AutoHdrService.State.Unknown)
                items.Add(new("autoHdr", "Global Auto HDR", auto == AutoHdrService.State.On, Target: id, Binding: binding));
            if (hdr.Enabled && settings.SdrSliderEnabled && HdrSliderService.IsSupported)
                items.Add(new("sdr", "SDR balance", null, (int)Math.Round(ClampSdr(settings.GetSdrBrightness(id)) * 10),
                    (int)(MinSdrBrightness * 10), 60, id, binding));
            if (!hdr.Enabled && settings.BrightnessSliderEnabled && brightness >= 0)
            {
                items.Add(new("brightness", "Brightness", null, brightness, 0, 100, id, binding));
                if (_canDim && _dimRevealed && brightness == 0 && _lastKnownBrightness == 0)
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
        if (item.Id is "play" or "pause" or "previous" or "next") return await MediaSession.Apply(item, current);
        if (!current()) return false;
        if (item.Id is "moveAll" or "returnAll" || item.Id.StartsWith("move.") || item.Id.StartsWith("return."))
            return await WatchMove(item, current);

        return await Dispatcher.InvokeAsync(async () =>
        {
            if (!current() || _actionInProgress || _editMode || _sceneInProgress) return false;
            var settings = AppSettings.Current;
            switch (item.Id)
            {
                case "cycle" when !_audioSwitchInProgress && AudioManager.ConfiguredSlots(settings).Count >= 2:
                    if (AudioManager.GetCurrentDefaultId() != item.Binding) return false;
                    await DoSwitchAudio();
                    return AudioManager.GetCurrentDefaultId() != item.Binding;
                case "controller" when ControllerControlsEnabled == item.On:
                    DoToggleGopher();
                    return ControllerControlsEnabled != item.On;
                case "couch" when settings.Couch.Configured && settings.Couch.Active == item.On &&
                    item.Target == settings.SelectedDisplayId && !DisplayBusy:
                    await RunCouchToggle(() => current() && AppSettings.Current.Couch.Active == item.On &&
                        item.Target == AppSettings.Current.SelectedDisplayId);
                    return AppSettings.Current.Couch.Active != item.On;
                case "morning" when settings.Morning.Configured && settings.Morning.Active == item.On &&
                    item.Target == settings.SelectedDisplayId && !DisplayBusy:
                    await RunMorningToggle(() => current() && AppSettings.Current.Morning.Active == item.On &&
                        item.Target == AppSettings.Current.SelectedDisplayId);
                    return AppSettings.Current.Morning.Active != item.On;
            }
            if (DisplayBusy || _display is not { CanAddress: true } display ||
                display.Id != item.Target || item.Binding != _watchDisplayRevision.ToString()) return false;
            switch (item.Id)
            {
                case "hdr" when HdrDetector.IsEnabled(display) == item.On: await DoToggleHdr(); break;
                case "autoHdr" when settings.AutoHdrEnabled: await DoToggleAutoHdr(item.On); break;
                case "brightness" when settings.BrightnessSliderEnabled: await ApplyBrightnessValue(value!.Value); break;
                case "sdr" when settings.SdrSliderEnabled: await ApplySdrValue(value!.Value / 10.0); break;
                case "dim" when _dimRevealed && SelectedDimLevel == item.Value: ApplyDimValue(value!.Value); break;
                default: return false;
            }
            // The popup's existing queues perform hardware operations off-thread.
            // Wait for their completion before offering the next write.
            while ((_brightnessSetInProgress || _sdrSetInProgress) && current())
                await Task.Delay(20);
            return _display?.Id == item.Target && current();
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
