using System.Drawing;
using System.Runtime.InteropServices;

namespace PCCompanion;

internal static class DisplayRotation
{
    private const int CurrentSettings = -1;
    private const uint TestOnly = 2;
    private const uint SaveForUser = 1;
    private const uint Position = 0x20;
    private const uint Orientation = 0x80;
    private const uint WidthAndHeight = 0x180000;
    private const uint Landscape = 0;       // DMDO_DEFAULT
    private const uint PortraitFlipped = 3; // DMDO_270

    public static string? GetOrientation(DisplayMonitor? display)
    {
        if (display is not { CanAddress: true, IsPrimary: false } || !Read(display, out var mode))
            return null;
        return mode.Rotation switch
        {
            Landscape => "landscape",
            PortraitFlipped => "portrait-flipped",
            _ => "other"
        };
    }

    public static void ToggleSecondary()
    {
        var monitors = HdrDetector.GetMonitors();
        var display = HdrDetector.Secondary(monitors);
        var primary = monitors.Find(m => m.IsPrimary);
        if (display is not { CanAddress: true } || primary is not { IsMirrored: false } ||
            !Read(display, out var mode) || !Read(primary, out var main))
        {
            Logger.Log("Rotate second monitor: an extended secondary display is required.");
            return;
        }

        mode = NextMode(mode, main.Bounds);
        int result = ChangeDisplaySettingsEx(display.SourceName, ref mode, 0, TestOnly, 0);
        if (result != 0)
        {
            Logger.Log($"Rotate {display.Label}: Windows rejected the requested mode ({result}).");
            return;
        }

        // A display number may be reused after a cable change during the mode test.
        var current = HdrDetector.Secondary(HdrDetector.GetMonitors());
        if (current is not { CanAddress: true } || current.Id != display.Id ||
            current.SourceName != display.SourceName) return;
        result = ChangeDisplaySettingsEx(display.SourceName, ref mode, 0, SaveForUser, 0);
        if (result != 0) Logger.Log($"Rotate {display.Label}: Windows returned {result}.");
    }

    internal static DisplayMode NextMode(DisplayMode mode, Rectangle primary)
    {
        uint next = mode.Rotation == Landscape ? PortraitFlipped : Landscape;
        if ((mode.Rotation & 1) != (next & 1))
        {
            // Keep the shared edge attached when the second monitor is left of or above the main one.
            if (mode.Bounds.Right == primary.Left) mode.X = primary.Left - mode.Height;
            if (mode.Bounds.Bottom == primary.Top) mode.Y = primary.Top - mode.Width;
            (mode.Width, mode.Height) = (mode.Height, mode.Width);
        }
        mode.Rotation = next;
        mode.Fields |= Position | Orientation | WidthAndHeight;
        return mode;
    }

    private static bool Read(DisplayMonitor display, out DisplayMode mode)
    {
        mode = new DisplayMode { Size = (ushort)Marshal.SizeOf<DisplayMode>() };
        return EnumDisplaySettings(display.SourceName, CurrentSettings, ref mode) &&
            mode.Width > 0 && mode.Height > 0 && mode.Rotation <= 3;
    }

    // DEVMODEW. Retain the driver's other fields, including refresh rate and color depth.
    [StructLayout(LayoutKind.Explicit, Size = 220)]
    internal struct DisplayMode
    {
        [FieldOffset(68)] public ushort Size;
        [FieldOffset(72)] public uint Fields;
        [FieldOffset(76)] public int X;
        [FieldOffset(80)] public int Y;
        [FieldOffset(84)] public uint Rotation;
        [FieldOffset(172)] public int Width;
        [FieldOffset(176)] public int Height;
        public readonly Rectangle Bounds => new(X, Y, Width, Height);
    }

    [DllImport("user32.dll", EntryPoint = "EnumDisplaySettingsW", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettings(string device, int index, ref DisplayMode mode);

    [DllImport("user32.dll", EntryPoint = "ChangeDisplaySettingsExW", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsEx(string device, ref DisplayMode mode,
        nint window, uint flags, nint parameter);
}
