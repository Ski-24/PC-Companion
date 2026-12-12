using System.Windows.Threading;

namespace PCCompanion;

// Owned by the popup's dispatcher, even while the popup is hidden.
internal sealed class DisplayDimmer
{
    private readonly Dictionary<string, MonitorDimWindow> _windows = new(StringComparer.OrdinalIgnoreCase);
    private string? _singleDisplayId;
    private MonitorDimWindow.WindowEvents? _windowEvents;

    public int GetLevel(string? id)
    {
        if (id is null) return 0;
        if (_singleDisplayId == id) return DimOverlay.Level;
        return _windows.TryGetValue(id, out var window) ? window.Level : 0;
    }

    public void UpdateLayout(IReadOnlyList<DisplayMonitor> displays)
    {
        string? singleId = displays.Count == 1 && displays[0].CanAddress ? displays[0].Id : null;
        if (singleId != _singleDisplayId)
        {
            // The Magnification effect is desktop-wide. Clear it before changing backends.
            Reset();
            _singleDisplayId = singleId;
        }

        foreach (string id in _windows.Keys.ToArray())
        {
            var display = displays.FirstOrDefault(m => m.Id == id);
            if (display is not { CanAddress: true } || HdrDetector.IsEnabled(display) ||
                !_windows[id].Apply(display.Bounds, _windows[id].Level))
                Clear(id);
        }
    }

    public bool SetLevel(DisplayMonitor display, int level)
    {
        if (level == 0) return Clear(display.Id);
        if (!display.CanAddress) return false;
        if (_singleDisplayId == display.Id) return DimOverlay.SetLevel(level);
        // If restoring the old desktop-wide effect failed, avoid stacking both effects.
        if (DimOverlay.Level > 0) return false;

        if (_windows.TryGetValue(display.Id, out var window))
            return window.Apply(display.Bounds, level);

        window = new MonitorDimWindow();
        if (!window.Apply(display.Bounds, level))
        {
            window.Dispose();
            return false;
        }
        _windows.Add(display.Id, window);
        _windowEvents ??= new MonitorDimWindow.WindowEvents(Dispatcher.CurrentDispatcher, KeepOnTop);
        KeepOnTop();
        return true;
    }

    public bool Clear(string id)
    {
        if (_singleDisplayId == id) return DimOverlay.SetLevel(0);
        if (_windows.Remove(id, out var window)) window.Dispose();
        if (_windows.Count == 0)
        {
            _windowEvents?.Dispose();
            _windowEvents = null;
        }
        return true;
    }

    private void Reset()
    {
        DimOverlay.Reset();
        foreach (var window in _windows.Values) window.Dispose();
        _windows.Clear();
        _windowEvents?.Dispose();
        _windowEvents = null;
    }

    public void Shutdown()
    {
        Reset();
        DimOverlay.Shutdown();
    }

    private void KeepOnTop()
    {
        foreach (var window in _windows.Values) window.KeepOnTop();
    }
}
