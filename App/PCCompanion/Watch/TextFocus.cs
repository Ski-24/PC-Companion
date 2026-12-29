using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Automation;
using System.Windows.Automation.Text;

namespace PCCompanion.Watch;

// UIA directly addresses the selected edit. Never synthesize keys, change
// focus, use the clipboard, invoke a default button or submit a form.
internal static class TextFocus
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Position { public int X, Y; }
    [DllImport("user32.dll")] private static extern bool GetPhysicalCursorPos(out Position p);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint child, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint window, StringBuilder name, int size);

    internal static (int, int)? Cursor() => GetPhysicalCursorPos(out var p) ? (p.X, p.Y) : null;

    internal static TextTarget? Capture((int X, int Y)? click)
    {
        var window = GetForegroundWindow();
        if (window == 0 || AutomationElement.FocusedElement is not { } field) return null;
        var info = field.Current;
        if (info.ProcessId == Environment.ProcessId || !info.HasKeyboardFocus ||
            !info.IsEnabled || info.IsOffscreen || info.IsPassword ||
            info.ControlType != ControlType.Edit && info.ControlType != ControlType.ComboBox) return null;
        if (click is { } point && !info.BoundingRectangle.Contains(point.X, point.Y)) return null;
        var name = new StringBuilder(256);
        if (GetClassName(window, name, name.Capacity) == 0 ||
            name.ToString() is "#32770" or "ConsoleWindowClass" or "CASCADIA_HOSTING_WINDOW_CLASS") return null;

        bool web = false, owned = false;
        var node = field;
        for (int i = 0; node != null && i < 96; i++, node = TreeWalker.RawViewWalker.GetParent(node))
        {
            var parent = node.Current;
            if (parent.IsPassword) return null;
            if (parent.ControlType == ControlType.Document)
            {
                // Restrict browser fields to a page, excluding the address bar,
                // browser UI and developer consoles.
                if (node.GetCurrentPropertyValue(ValuePattern.ValueProperty, true) is not string url ||
                    !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
                    return null;
                web = true;
            }
            nint handle = parent.NativeWindowHandle;
            if (handle == window || handle != 0 && GetAncestor(handle, 2) == window) owned = true;
            if (handle == window || owned && web) break;
        }
        // Ordinary native single-line edits only. Terminals, documents,
        // custom editors and non-editable combo pickers get no grant.
        bool native = info.ControlType == ControlType.Edit &&
            (info.FrameworkId == "WPF" && info.ClassName == "TextBox" ||
             info.FrameworkId == "Win32" && info.ClassName.Equals("Edit", StringComparison.OrdinalIgnoreCase));
        if (!owned || !web && !native ||
            field.GetCurrentPropertyValue(AutomationElement.IsPasswordProperty, true) is not false ||
            !field.TryGetCurrentPattern(ValuePattern.Pattern, out var raw) ||
            raw is not ValuePattern value || value.Current.IsReadOnly) return null;
        // Browser autocomplete boxes often expose writable ValuePattern
        // without TextPattern. Never accept a native drop-down list.
        if (info.ControlType == ControlType.ComboBox && !web) return null;
        var original = value.Current.Value;
        if (original.Length > 4096 || original.Any(char.IsControl)) return null;

        // Use the selected range if the provider exposes a reliable one.
        // Otherwise preserve all existing text and offer explicit append.
        int start = original.Length, length = 0;
        if (original.Length > 0 && field.TryGetCurrentPattern(TextPattern.Pattern, out var pattern) &&
            pattern is TextPattern text && text.SupportedTextSelection != SupportedTextSelection.None &&
            text.GetSelection() is [var selection])
        {
            var prefix = text.DocumentRange;
            prefix.MoveEndpointByRange(TextPatternRangeEndpoint.End, selection, TextPatternRangeEndpoint.Start);
            string before = prefix.GetText(4097), selected = selection.GetText(4097);
            if (original.StartsWith(before + selected, StringComparison.Ordinal))
                (start, length) = (before.Length, selected.Length);
        }
        bool StillFocused() => GetForegroundWindow() == window && field.Current.HasKeyboardFocus &&
            field.Current.IsEnabled && !field.Current.IsPassword && !field.Current.IsOffscreen &&
            AutomationElement.FocusedElement is { } current && Automation.Compare(current, field);
        if (!StillFocused()) return null;
        string stamp = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(original)));
        string binding = $"{window}:{info.ProcessId}:{string.Join(".", field.GetRuntimeId())}:{start}:{length}:{stamp}";
        return new(binding, original.Length > 0 && start == original.Length, (input, valid) =>
        {
            if (!StillFocused() || value.Current.IsReadOnly || value.Current.Value != original || !valid()) return false;
            value.SetValue(original.Remove(start, length).Insert(start, input));
            return true;
        });
    }
}
