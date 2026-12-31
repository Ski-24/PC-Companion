using System.Runtime.InteropServices;

namespace PCCompanion;

// A display's device interface path survives changes to its Windows display number.
// The native source name and HMONITOR are refreshed before issuing any hardware write.
internal sealed record DisplayMonitor(string Id, string SourceName, string Name, nint Handle,
    bool IsPrimary, bool IsMirrored, DisplayTarget? Target, System.Drawing.Rectangle Bounds)
{
    public System.Drawing.Rectangle WorkArea { get; init; }
    public bool CanAddress => !IsMirrored && Target.HasValue && Id != SourceName;

    public string Label => $"{SourceName.Split("DISPLAY")[^1]} · {Name}" +
        (IsPrimary ? " (Primary)" : "") + (IsMirrored ? " (Mirrored)" : "");
}

internal readonly record struct DisplayTarget(uint AdapterLow, int AdapterHigh, uint Id);

static class HdrDetector
{
    private const uint ActivePaths = 2;
    private const int InsufficientBuffer = 122;

    public static List<DisplayMonitor> GetMonitors()
    {
        var sources = new List<(nint Handle, string Name, bool Primary,
            System.Drawing.Rectangle Bounds, System.Drawing.Rectangle WorkArea)>();
        EnumDisplayMonitors(0, 0, (handle, _, _, _) =>
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(handle, ref info))
                sources.Add((handle, info.DeviceName, (info.Flags & 1) != 0,
                    System.Drawing.Rectangle.FromLTRB(info.Monitor.Left, info.Monitor.Top,
                        info.Monitor.Right, info.Monitor.Bottom),
                    System.Drawing.Rectangle.FromLTRB(info.Work.Left, info.Work.Top,
                        info.Work.Right, info.Work.Bottom)));
            return true;
        }, 0);

        var paths = new List<(string Source, TargetName Name, DisplayTarget Target)>();
        foreach (var path in QueryPaths())
        {
            var source = new SourceName { Header = Header<SourceName>(1, path.Source.Adapter, path.Source.Id) };
            if (DisplayConfigGetDeviceInfo(ref source) != 0) continue;
            var name = new TargetName { Header = Header<TargetName>(2, path.Target.Adapter, path.Target.Id) };
            DisplayConfigGetDeviceInfo(ref name);
            var target = new DisplayTarget(path.Target.Adapter.Low, path.Target.Adapter.High, path.Target.Id);
            paths.Add((source.Name, name, target));
        }

        // Mirrored paths share one desktop source and HMONITOR. Treat them as a group
        // and suppress writes where the physical monitor cannot be targeted unambiguously.
        return sources.Select(source =>
        {
            var matches = paths.Where(path => path.Source == source.Name).ToArray();
            if (matches.Length == 0)
                return new DisplayMonitor(source.Name, source.Name, "Display",
                    source.Handle, source.Primary, false, null, source.Bounds) { WorkArea = source.WorkArea };
            var match = matches[0];
            string id = matches.Length == 1 && !string.IsNullOrWhiteSpace(match.Name.DevicePath)
                ? match.Name.DevicePath : source.Name;
            string name = matches.Length > 1 ? "Displays" :
                string.IsNullOrWhiteSpace(match.Name.FriendlyName) ? "Display" : match.Name.FriendlyName;
            return new DisplayMonitor(id, source.Name, name, source.Handle, source.Primary,
                matches.Length > 1, match.Target, source.Bounds) { WorkArea = source.WorkArea };
        }).OrderByDescending(monitor => monitor.IsPrimary)
          .ThenBy(monitor => monitor.SourceName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static DisplayMonitor? Find(string id) =>
        GetMonitors().Find(monitor => string.Equals(monitor.Id, id, StringComparison.OrdinalIgnoreCase));

    public static DisplayMonitor? Primary() => GetMonitors().FirstOrDefault();

    public static DisplayMonitor? Secondary(IEnumerable<DisplayMonitor> monitors) =>
        monitors.Where(m => !m.IsPrimary && !m.IsMirrored && m.WorkArea.Width > 0 && m.WorkArea.Height > 0)
            .OrderBy(m => int.TryParse(m.SourceName.Split("DISPLAY")[^1], out int number)
                ? number : int.MaxValue)
            .FirstOrDefault();

    public static bool IsEnabled() => IsEnabled(Primary());

    public static bool IsEnabled(DisplayMonitor? monitor) => GetAdvancedColorState(monitor).Enabled;

    public static (bool Supported, bool Enabled) GetAdvancedColorState() => GetAdvancedColorState(Primary());

    public static (bool Supported, bool Enabled) GetAdvancedColorState(DisplayMonitor? monitor)
    {
        var state = ReadHdr(monitor);
        return (state.Supported, state.Enabled);
    }

    public static bool SetEnabled(string displayId, bool enabled)
    {
        var monitor = Find(displayId);
        var state = ReadHdr(monitor);
        if (!state.Supported || monitor?.Target is not { } target) return false;
        if (state.Enabled == enabled) return true;

        // Windows 11 24H2 separates HDR and wide-color (ACM). Avoid changing ACM when
        // its HDR-specific API is present. Older versions use the advanced-color setter.
        var adapter = new Luid { Low = target.AdapterLow, High = target.AdapterHigh };
        var request = new SetColorState
        {
            Header = Header<SetColorState>(state.Modern ? 16 : 10, adapter, target.Id),
            Value = enabled ? 1u : 0u,
        };
        int error = DisplayConfigSetDeviceInfo(ref request);
        if (error != 0) Logger.Log($"Set HDR on {monitor.SourceName}: Windows error {error}");
        return error == 0;
    }

    private static (bool Supported, bool Enabled, bool Modern) ReadHdr(DisplayMonitor? monitor)
    {
        if (monitor is null || !monitor.CanAddress || monitor.Target is not { } target) return default;
        var adapter = new Luid { Low = target.AdapterLow, High = target.AdapterHigh };
        var modern = new ColorInfo2 { Header = Header<ColorInfo2>(15, adapter, target.Id) };
        if (DisplayConfigGetDeviceInfo(ref modern) == 0)
        {
            bool enabled = (modern.Value & (1u << 5)) != 0 || modern.ActiveColorMode == 2;
            return ((modern.Value & (1u << 4)) != 0 || enabled, enabled, true);
        }

        var legacy = new ColorInfo { Header = Header<ColorInfo>(9, adapter, target.Id) };
        if (DisplayConfigGetDeviceInfo(ref legacy) != 0) return default;
        bool legacyEnabled = (legacy.Value & 2u) != 0;
        return ((legacy.Value & 1u) != 0 || legacyEnabled, legacyEnabled, false);
    }

    private static PathInfo[] QueryPaths()
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (GetDisplayConfigBufferSizes(ActivePaths, out uint pathCount, out uint modeCount) != 0)
                break;
            var paths = new PathInfo[pathCount];
            var modes = new ModeInfo[modeCount];
            int error = QueryDisplayConfig(ActivePaths, ref pathCount, paths, ref modeCount, modes, 0);
            if (error == 0) return paths[..(int)pathCount];
            if (error != InsufficientBuffer) break;
        }
        return [];
    }

    private static InfoHeader Header<T>(int type, Luid adapter, uint id) where T : struct =>
        new() { Type = type, Size = (uint)Marshal.SizeOf<T>(), Adapter = adapter, Id = id };

    private delegate bool MonitorCallback(nint monitor, nint hdc, nint rect, nint data);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(nint hdc, nint clip, MonitorCallback callback, nint data);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")] private static extern int QueryDisplayConfig(uint flags, ref uint paths, [Out] PathInfo[] pathInfo, ref uint modes, [Out] ModeInfo[] modeInfo, nint topology);
    [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(ref SourceName info);
    [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(ref TargetName info);
    [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(ref ColorInfo info);
    [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(ref ColorInfo2 info);
    [DllImport("user32.dll")] private static extern int DisplayConfigSetDeviceInfo(ref SetColorState info);

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect Monitor, Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Luid { public uint Low; public int High; }
    [StructLayout(LayoutKind.Sequential)]
    private struct InfoHeader { public int Type; public uint Size; public Luid Adapter; public uint Id; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SourceName
    {
        public InfoHeader Header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct TargetName
    {
        public InfoHeader Header;
        public uint Flags, OutputTechnology;
        public ushort EdidManufacturer, EdidProduct;
        public uint ConnectorInstance;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string FriendlyName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DevicePath;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct ColorInfo { public InfoHeader Header; public uint Value, Encoding, BitsPerChannel; }
    [StructLayout(LayoutKind.Sequential)]
    private struct ColorInfo2 { public InfoHeader Header; public uint Value, Encoding, BitsPerChannel, ActiveColorMode; }
    [StructLayout(LayoutKind.Sequential)]
    private struct SetColorState { public InfoHeader Header; public uint Value; }
    [StructLayout(LayoutKind.Sequential)]
    private struct PathSource { public Luid Adapter; public uint Id, ModeIndex, Status; }
    [StructLayout(LayoutKind.Sequential)]
    private struct PathTarget
    {
        public Luid Adapter;
        public uint Id, ModeIndex, Technology, Rotation, Scaling;
        public uint RefreshNumerator, RefreshDenominator, ScanLineOrdering;
        public int Available;
        public uint Status;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct PathInfo { public PathSource Source; public PathTarget Target; public uint Flags; }
    // The mode buffer is required by QueryDisplayConfig. Its contents are unused.
    [StructLayout(LayoutKind.Sequential, Size = 64)] private struct ModeInfo { private ulong _alignment; }
}
