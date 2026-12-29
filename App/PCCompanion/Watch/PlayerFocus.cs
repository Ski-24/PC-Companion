using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace PCCompanion.Watch;

// UI Automation runs off the WPF dispatcher. Inspect only the focused
// element and its ancestors. Never look for a player in a background tab.
internal static class PlayerFocus
{
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint window, uint flags);
    private static readonly SemaphoreSlim Reading = new(1, 1);

    private sealed record Focus(nint Window, string Binding);

    private static Focus? Inspect()
    {
        try
        {
            var window = GetForegroundWindow();
            if (window == 0 || AutomationElement.FocusedElement is not { } focus) return null;
            var type = focus.Current.ControlType;
            if (!focus.Current.IsEnabled || focus.Current.IsOffscreen || focus.Current.IsPassword ||
                type == ControlType.Edit || type == ControlType.ComboBox || type == ControlType.MenuItem)
                return null;

            // The HTML player itself or one of its two arrow-operated sliders.
            // A search box, comment, menu, or generic page focus is insufficient.
            bool slider = type == ControlType.Slider;
            var node = focus;
            bool player = false;
            for (int i = 0; node != null && i < 20; i++, node = TreeWalker.RawViewWalker.GetParent(node))
            {
                if (node.Current.ControlType == ControlType.Document)
                {
                    if (!player || node.GetCurrentPropertyValue(ValuePattern.ValueProperty, true) is not string url ||
                        !VideoPlayer.IsVideo(url)) return null;
                    var id = string.Join(".", focus.GetRuntimeId());
                    // Verify this accessibility tree belongs to the foreground window.
                    for (int j = 0; node != null && j < 18; j++, node = TreeWalker.RawViewWalker.GetParent(node))
                    {
                        nint handle = node.Current.NativeWindowHandle;
                        if (handle == 0) continue;
                        if (handle != window && GetAncestor(handle, 2) != window) return null;
                        if (!focus.Current.HasKeyboardFocus || GetForegroundWindow() != window) return null;
                        return new(window, $"{window}:{id}:{url}");
                    }
                    return null;
                }
                if (!player)
                {
                    var classes = node.Current.ClassName.Split(' ');
                    player = node.Current.AutomationId == "movie_player" || classes.Contains("html5-video-player");
                    if (!player && !slider) return null;
                    if (i == 0 && slider && !classes.Contains("ytp-progress-bar") &&
                        !classes.Contains("ytp-volume-panel") && !classes.Contains("ytp-volume-slider")) return null;
                }
            }
        }
        catch (Exception) { /* Providers can disappear during a tab or window switch. */ }
        return null;
    }

    // A hung browser must not block other controls or accumulate UIA workers.
    private static async Task<Focus?> Read()
    {
        if (!Reading.Wait(0)) return null;
        var probe = Task.Run(() =>
        {
            try { return Inspect(); }
            finally { Reading.Release(); }
        });
        try { return await probe.WaitAsync(TimeSpan.FromMilliseconds(350)); }
        catch (TimeoutException) { return null; }
    }

    public static async Task<Choice[]> Choices() => VideoPlayer.Choices((await Read())?.Binding);

    public static async Task<bool> Apply(Choice item, Func<bool> current)
    {
        if (!current() || await Read() is not { } focus) return false;
        return VideoPlayer.Apply(item, focus.Binding, current,
            up => DualSenseGopherControls.StepVideoVolume(focus.Window, up));
    }
}
