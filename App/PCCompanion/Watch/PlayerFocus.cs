namespace PCCompanion.Watch;

// UI Automation runs off the WPF dispatcher. Inspect only the focused
// element and its ancestors. Never look for a player in a background tab.
internal static class PlayerFocus
{
    private static readonly SemaphoreSlim Reading = new(1, 1);

    private sealed record Focus(nint Window, string Binding);

    private static Focus? Inspect()
    {
        try
        {
            var focus = BrowserFocus.Capture();
            if (focus != null && VideoPlayer.IsVideo(focus.Document))
                return new(focus.Window, $"{focus.Window}:{focus.PlayerId}:{focus.Document}");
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
