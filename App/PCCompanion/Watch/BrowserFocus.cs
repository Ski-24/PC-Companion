using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace PCCompanion.Watch;

// Read only the active focus path. The URL is checked locally and never sent
// to the Watch. A player must own the focus regardless of the window size.
internal sealed record BrowserFocus(nint Window, string PlayerId, string Document)
{
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint window, uint flags);

    internal static BrowserFocus? Capture()
    {
        var window = GetForegroundWindow();
        if (window == 0 || AutomationElement.FocusedElement is not { } focus) return null;
        if (!focus.Current.IsEnabled || focus.Current.IsPassword) return null;

        // Chrome can focus the actual video surface, a grouping element inside
        // the player, the player root, or one of its sliders. Never climb out
        // of a text editor, a link, a menu, or an unrelated slider.
        string? player = null;
        var node = focus;
        for (int i = 0; node != null && i < 24; i++, node = TreeWalker.RawViewWalker.GetParent(node))
        {
            var type = node.Current.ControlType;
            if (type == ControlType.Document)
            {
                if (player == null || node.GetCurrentPropertyValue(ValuePattern.ValueProperty, true) is not string url ||
                    url.Length == 0) return null;
                for (int j = 0; node != null && j < 24; j++, node = TreeWalker.RawViewWalker.GetParent(node))
                {
                    nint handle = node.Current.NativeWindowHandle;
                    if (handle == 0) continue;
                    if (handle != window && GetAncestor(handle, 2) != window) return null;
                    // Re-read focus after walking the tree. Keep the grant bound
                    // to the player, so its overlay appearing doesn't change it.
                    if (AutomationElement.FocusedElement is not { } current ||
                        !Automation.Compare(focus, current) || GetForegroundWindow() != window) return null;
                    return new(window, player, url);
                }
                return null;
            }

            if (player != null) continue;
            if (type == ControlType.Edit || type == ControlType.ComboBox || type == ControlType.Hyperlink ||
                type == ControlType.Menu || type == ControlType.MenuItem || type == ControlType.List ||
                type == ControlType.ListItem || type == ControlType.Button || type == ControlType.CheckBox ||
                type == ControlType.RadioButton || type == ControlType.TabItem || type == ControlType.ToolBar ||
                type == ControlType.Window || node.Current.IsPassword) return null;
            string classes = node.Current.ClassName;
            if (type == ControlType.Slider && !VideoPlayer.IsPlayerSlider(classes)) return null;
            if (VideoPlayer.IsPlayerRoot(node.Current.AutomationId, classes))
            {
                if (node.Current.IsOffscreen || !node.Current.IsEnabled) return null;
                player = string.Join(".", node.GetRuntimeId());
            }
        }
        return null;
    }
}
