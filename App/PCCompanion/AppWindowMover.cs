using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace PCCompanion;

internal sealed record MovableApp(string Executable, string Name, int WindowCount);
internal sealed record MoveAppsSnapshot(DisplayMonitor? Source, DisplayMonitor? Destination, List<MovableApp> Apps);
internal sealed record MoveAllSnapshot(DisplayMonitor? Destination, bool BringBack, int WindowCount, int ProtectedCount)
{
    internal DisplayMonitor? Source { get; init; }
}
internal readonly record struct AppMoveResult(int Requested, int Moved, bool DestinationMissing = false);

internal static class AppWindowMover
{
    private const uint NearestMonitor = 2;
    private const int ExStyle = -20;
    private const int Style = -16;
    private const int Caption = 0x00C00000;
    private const int ToolWindow = 0x80;
    private const int NoActivate = 0x08000000;
    private const int OwnerWindow = 4;
    private const int Cloaked = 14;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint MoveFlags = 0x0004 | 0x0010 | 0x0200 | 0x4000; // no z-order, no activation, async
    private const uint AsyncPlacement = 4;
    private const uint ShowMinimized = 2;
    private const uint RestoreWithoutActivation = 4; // SW_SHOWNOACTIVATE
    private const uint ShowWithoutActivation = 8; // SW_SHOWNA
    private const uint ShowMaximized = 3;
    private static readonly StringComparer AppComparer = StringComparer.OrdinalIgnoreCase;
    private static readonly HashSet<string> ShellProcesses = new(AppComparer)
    {
        "ApplicationFrameHost.exe", "SearchHost.exe", "SearchApp.exe", "ShellExperienceHost.exe",
        "StartMenuExperienceHost.exe", "TextInputHost.exe", "LockApp.exe",
    };

    private sealed record History(string PrimaryId, string SecondaryId, Dictionary<AppWindow, Rectangle> Positions);
    private static volatile History? _history;
    private static nint _beforePopup;

    // Called just before the popup takes focus. A tray click can activate the
    // shell first, in which case use the frontmost visible app underneath it.
    public static void CaptureForeground()
    {
        nint handle = GetForegroundWindow();
        GetWindowThreadProcessId(handle, out var process);
        if (process == Environment.ProcessId) return;
        if (IsTray(handle))
            handle = GetWindows(null, null, frontOnly: true).FirstOrDefault().Handle;
        _beforePopup = handle;
    }

    private static bool IsTray(nint handle) => handle == 0 ||
        WindowClass(handle) is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or
            "NotifyIconOverflowWindow" or "TopLevelWindowForOverflowXamlIsland";

    private static nint ForegroundApp()
    {
        nint handle = GetForegroundWindow();
        GetWindowThreadProcessId(handle, out var process);
        if (process == Environment.ProcessId || IsTray(handle))
            handle = _beforePopup;
        var owner = GetAncestor(handle, 3); // GA_ROOTOWNER, including an active dialog's parent
        return owner == 0 ? handle : owner;
    }

    private static string WindowClass(nint handle)
    {
        var name = new StringBuilder(128);
        GetClassName(handle, name, name.Capacity);
        return name.ToString();
    }

    private static bool IsProtected(AppWindow window, DisplayMonitor source, nint foreground)
    {
        GetWindowThreadProcessId(foreground, out uint process);
        if (!IsWindowEnabled(window.Handle) || MoveAllPlan.IsActive(window, foreground, process) ||
            MoveAllPlan.LooksLikeGame(window.Executable, WindowClass(window.Handle)))
            return true;
        // Some games minimize when the tray gets focus. GetWindowRect would
        // only see the minimized icon, so inspect the restore bounds instead.
        Rectangle frame;
        if (IsIconic(window.Handle))
        {
            var placement = new WindowPlacement { Length = (uint)Marshal.SizeOf<WindowPlacement>() };
            if (!GetWindowPlacement(window.Handle, ref placement)) return true;
            frame = placement.ScreenPosition(source);
        }
        else
        {
            if (!GetWindowRect(window.Handle, out var bounds)) return true;
            frame = bounds.ToRectangle();
        }
        return MoveAllPlan.IsFullScreen(frame, source.Bounds, IsZoomed(window.Handle),
            (GetWindowLong(window.Handle, Style) & Caption) == Caption);
    }

    public static MoveAllSnapshot GetAllSnapshot()
    {
        var dpiContext = SetThreadDpiAwarenessContext(-4);
        try { return PlanAll().Snapshot; }
        finally { if (dpiContext != 0) SetThreadDpiAwarenessContext(dpiContext); }
    }

    private static (MoveAllSnapshot Snapshot, MoveAllPlan? Plan) PlanAll()
    {
        var (secondary, primary) = GetRoute(HdrDetector.GetMonitors(), bringBack: true);
        if (secondary is null || primary is null || primary.IsMirrored)
            return (new(null, false, 0, 0), null);

        var history = _history;
        Dictionary<AppWindow, Rectangle> saved = history is not null &&
            AppComparer.Equals(primary.Id, history.PrimaryId) && AppComparer.Equals(secondary.Id, history.SecondaryId)
                ? history.Positions : [];
        var candidates = new List<MoveAllPlan.Candidate>();
        var foreground = ForegroundApp();
        foreach (var window in GetWindows(null, null))
        {
            var handle = MonitorFromWindow(window.Handle, NearestMonitor);
            bool onSecondary = handle == secondary.Handle;
            if (handle != primary.Handle && !(onSecondary && saved.ContainsKey(window))) continue;
            var source = onSecondary ? secondary : primary;
            candidates.Add(new(window, onSecondary, IsProtected(window, source, foreground)));
        }
        var plan = MoveAllPlan.Create(candidates, saved);
        return (new(plan.BringBack ? primary : secondary, plan.BringBack, plan.Windows.Count, plan.ProtectedCount)
            { Source = plan.BringBack ? secondary : primary }, plan);
    }

    public static async Task<AppMoveResult> MoveAllAsync(MoveAllSnapshot expected)
    {
        var (plan, queued) = await Task.Run(() => QueueAll(expected)).ConfigureAwait(false);
        if (plan is null || expected.Source is not { } source || expected.Destination is not { } destination)
            return new(0, 0, true);

        int moved = await WaitForMoves(queued.Keys.ToList(), destination,
            window => plan.RecordSuccess(window, queued[window])).ConfigureAwait(false);
        _history = plan.BringBack
            ? new(destination.Id, source.Id, plan.ReturnPositions)
            : new(source.Id, destination.Id, plan.ReturnPositions);
        return new(plan.Windows.Count, moved);
    }

    private static (MoveAllPlan? Plan, Dictionary<AppWindow, Rectangle> Queued) QueueAll(MoveAllSnapshot expected)
    {
        var dpiContext = SetThreadDpiAwarenessContext(-4);
        try
        {
            var (snapshot, plan) = PlanAll();
            if (plan is null || snapshot.BringBack != expected.BringBack ||
                snapshot.Source is not { } source || snapshot.Destination is not { } destination ||
                !SameMonitor(source, expected.Source) || !SameMonitor(destination, expected.Destination))
                return (null, []);

            var queued = new Dictionary<AppWindow, Rectangle>();
            foreach (var window in plan.Windows)
            {
                if (!IsSameWindow(window) || MonitorFromWindow(window.Handle, NearestMonitor) != source.Handle ||
                    IsProtected(window, source, ForegroundApp())) continue;
                Rectangle? restoreTo = plan.BringBack ? plan.ReturnPositions[window] : null;
                if (MoveWindow(window.Handle, source, destination, out var original, restoreTo))
                    queued[window] = original;
            }
            return (plan, queued);
        }
        finally { if (dpiContext != 0) SetThreadDpiAwarenessContext(dpiContext); }
    }

    public static MoveAppsSnapshot GetSnapshot(bool bringBack = false)
    {
        var dpiContext = SetThreadDpiAwarenessContext(-4); // per-monitor DPI aware v2
        try
        {
            var (source, destination) = GetRoute(HdrDetector.GetMonitors(), bringBack);
            if (destination is null) return new(null, null, []);
            var apps = GetWindows(source, destination).GroupBy(w => w.Executable, AppComparer)
                .Select(group => new MovableApp(group.Key, GetAppName(group.Key), group.Count()))
                .OrderBy(app => app.Name, AppComparer)
                .ThenBy(app => app.Executable, AppComparer)
                .ToList();
            return new(source, destination, apps);
        }
        finally
        {
            if (dpiContext != 0) SetThreadDpiAwarenessContext(dpiContext);
        }
    }

    public static async Task<AppMoveResult> MoveAsync(string executable, DisplayMonitor expectedDestination,
        DisplayMonitor? expectedSource = null)
    {
        var request = await Task.Run(() => QueueMoves(executable, expectedDestination, expectedSource)).ConfigureAwait(false);
        if (request.DestinationMissing) return new(0, 0, true);
        int moved = await WaitForMoves(request.Windows, expectedDestination).ConfigureAwait(false);
        return new(request.Requested, moved);
    }

    private static async Task<int> WaitForMoves(List<AppWindow> pending, DisplayMonitor destination,
        Action<AppWindow>? onMoved = null)
    {
        int moved = 0;
        var elapsed = Stopwatch.StartNew();
        while (pending.Count > 0)
        {
            moved += pending.RemoveAll(window =>
            {
                if (!IsSameWindow(window) || IsIconic(window.Handle) ||
                    MonitorFromWindow(window.Handle, NearestMonitor) != destination.Handle) return false;
                onMoved?.Invoke(window);
                return true;
            });
            if (pending.Count == 0 || elapsed.ElapsedMilliseconds >= 1000) break;
            await Task.Delay(50).ConfigureAwait(false);
        }
        return moved;
    }

    private static (int Requested, List<AppWindow> Windows, bool DestinationMissing) QueueMoves(
        string executable, DisplayMonitor expectedDestination, DisplayMonitor? expectedSource)
    {
        var dpiContext = SetThreadDpiAwarenessContext(-4);
        try
        {
            var monitors = HdrDetector.GetMonitors();
            var (routeSource, destination) = GetRoute(monitors, expectedSource is not null);
            if (destination is null || !SameMonitor(destination, expectedDestination) ||
                !SameMonitor(routeSource, expectedSource))
                return (0, [], true);

            var windows = GetWindows(routeSource, destination, executable);
            var queued = new List<AppWindow>();
            foreach (var window in windows)
            {
                if (!IsSameWindow(window)) continue;
                var sourceHandle = MonitorFromWindow(window.Handle, NearestMonitor);
                if (routeSource is not null && sourceHandle != routeSource.Handle &&
                    sourceHandle != destination.Handle) continue;
                var source = monitors.Find(monitor => monitor.Handle == sourceHandle);
                if (source is null) continue;
                if (sourceHandle == destination.Handle || MoveWindow(window.Handle, source, destination, out _))
                    queued.Add(window);
            }
            return (windows.Count, queued, false);
        }
        finally
        {
            if (dpiContext != 0) SetThreadDpiAwarenessContext(dpiContext);
        }
    }

    internal static bool SameMonitor(DisplayMonitor? first, DisplayMonitor? second) =>
        first?.Handle == second?.Handle && AppComparer.Equals(first?.Id, second?.Id);

    private static (DisplayMonitor? Source, DisplayMonitor? Destination) GetRoute(
        List<DisplayMonitor> monitors, bool bringBack)
    {
        var secondary = monitors.Where(monitor => !monitor.IsPrimary && !monitor.IsMirrored &&
                monitor.WorkArea.Width > 0 && monitor.WorkArea.Height > 0)
            .OrderBy(monitor => int.TryParse(monitor.SourceName.Split("DISPLAY")[^1], out int number)
                ? number : int.MaxValue)
            .FirstOrDefault();
        if (!bringBack || secondary is null) return (null, secondary);
        var primary = monitors.Find(monitor => monitor.IsPrimary &&
            monitor.WorkArea.Width > 0 && monitor.WorkArea.Height > 0);
        return (secondary, primary);
    }

    private static List<AppWindow> GetWindows(DisplayMonitor? source, DisplayMonitor? destination,
        string? executable = null, bool frontOnly = false)
    {
        var windows = new List<AppWindow>();
        var paths = new Dictionary<uint, string?>();
        var className = new StringBuilder(128);
        EnumWindows((handle, _) =>
        {
            uint threadId = GetWindowThreadProcessId(handle, out uint processId);
            if (threadId == 0 || processId == Environment.ProcessId ||
                !IsWindowVisible(handle) || (frontOnly && IsIconic(handle)) || GetWindow(handle, OwnerWindow) != 0 ||
                (GetWindowLong(handle, ExStyle) & (ToolWindow | NoActivate)) != 0 ||
                GetWindowTextLength(handle) == 0 ||
                (DwmGetWindowAttribute(handle, Cloaked, out int cloaked, sizeof(int)) == 0 && cloaked != 0))
                return true;

            if (destination is not null)
            {
                var monitor = MonitorFromWindow(handle, NearestMonitor);
                if (monitor == destination.Handle || (source is not null && monitor != source.Handle))
                    return true;
            }

            if (!paths.TryGetValue(processId, out string? path))
                paths[processId] = path = GetExecutable(processId);
            if (path is null || (executable is not null && !AppComparer.Equals(path, executable)))
                return true;

            string fileName = Path.GetFileName(path);
            if (ShellProcesses.Contains(fileName)) return true;
            if (AppComparer.Equals(fileName, "explorer.exe"))
            {
                GetClassName(handle, className, className.Capacity);
                if (className.ToString() is not ("CabinetWClass" or "ExploreWClass")) return true;
            }
            windows.Add(new AppWindow(handle, processId, threadId, path));
            return !frontOnly;
        }, 0);
        return windows;
    }

    private static string? GetExecutable(uint processId)
    {
        nint process = OpenProcess(ProcessQueryLimitedInformation, false, processId);
        if (process == 0) return null;
        try
        {
            var path = new StringBuilder(32768);
            int length = path.Capacity;
            return QueryFullProcessImageName(process, 0, path, ref length) ? path.ToString() : null;
        }
        finally { CloseHandle(process); }
    }

    private static string GetAppName(string executable)
    {
        string fileName = Path.GetFileNameWithoutExtension(executable);
        if (AppComparer.Equals(fileName, "explorer")) return "File Explorer";
        try
        {
            var info = FileVersionInfo.GetVersionInfo(executable);
            if (!string.IsNullOrWhiteSpace(info.ProductName)) return info.ProductName.Trim();
            if (!string.IsNullOrWhiteSpace(info.FileDescription)) return info.FileDescription.Trim();
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return fileName;
    }

    private static bool IsSameWindow(AppWindow window) =>
        GetWindowThreadProcessId(window.Handle, out uint processId) == window.ThreadId &&
        window.ProcessId == processId;

    private static bool MoveWindow(nint handle, DisplayMonitor source, DisplayMonitor destination,
        out Rectangle original, Rectangle? restoreTo = null)
    {
        original = default;
        var placement = new WindowPlacement { Length = (uint)Marshal.SizeOf<WindowPlacement>() };
        if (!GetWindowPlacement(handle, ref placement)) return false;
        Rectangle Target(Rectangle current) => restoreTo.HasValue
            ? MoveAllPlan.FitOnDisplay(restoreTo.Value, destination.WorkArea, destination.WorkArea)
            : MoveAllPlan.FitOnDisplay(current, source.WorkArea, destination.WorkArea);
        if (placement.ShowCommand is ShowMaximized or ShowMinimized)
        {
            bool maximized = placement.ShowCommand == ShowMaximized;
            NativeRect maximizedBounds = default;
            if (maximized && !GetWindowRect(handle, out maximizedBounds))
                return false;

            // WINDOWPLACEMENT uses workspace coordinates for app windows. A taskbar at
            // the top or left shifts the origin relative to screen coordinates.
            original = placement.ScreenPosition(source);
            var rect = Target(original);
            rect.Offset(destination.Bounds.Left - destination.WorkArea.Left,
                destination.Bounds.Top - destination.WorkArea.Top);
            placement.NormalPosition = new NativeRect(rect);
            placement.Flags = AsyncPlacement;
            placement.ShowCommand = maximized ? ShowWithoutActivation : RestoreWithoutActivation;
            if (!SetWindowPlacement(handle, ref placement)) return false;
            if (!maximized) return true;

            // Updating the restore rectangle may leave an already-maximized window on
            // its current monitor. Move its live frame too, preserving the maximized state.
            var frame = maximizedBounds.ToRectangle();
            var work = destination.WorkArea;
            var origin = source.WorkArea;
            return SetWindowPos(handle, 0,
                work.Left + frame.Left - origin.Left, work.Top + frame.Top - origin.Top,
                work.Width + frame.Width - origin.Width, work.Height + frame.Height - origin.Height, MoveFlags);
        }

        if (!GetWindowRect(handle, out var bounds)) return false;
        original = bounds.ToRectangle();
        var target = Target(original);
        return SetWindowPos(handle, 0, target.X, target.Y, target.Width, target.Height, MoveFlags);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;

        public NativeRect(Rectangle rect) =>
            (Left, Top, Right, Bottom) = (rect.Left, rect.Top, rect.Right, rect.Bottom);

        public readonly Rectangle ToRectangle() => Rectangle.FromLTRB(Left, Top, Right, Bottom);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPlacement
    {
        public uint Length, Flags, ShowCommand;
        public NativePoint MinPosition, MaxPosition;
        public NativeRect NormalPosition;

        public readonly Rectangle ScreenPosition(DisplayMonitor source)
        {
            var position = NormalPosition.ToRectangle();
            position.Offset(source.WorkArea.Left - source.Bounds.Left, source.WorkArea.Top - source.Bounds.Top);
            return position;
        }
    }

    private delegate bool EnumWindowsCallback(nint handle, nint data);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint handle, int flags);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint handle);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(nint handle);
    [DllImport("user32.dll")] private static extern bool IsZoomed(nint handle);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsCallback callback, nint data);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint handle);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint handle, int command);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(nint handle, int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLength(nint handle);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint handle, StringBuilder name, int size);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint handle, out uint processId);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint handle, uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint handle, out NativeRect rect);
    [DllImport("user32.dll")] private static extern bool GetWindowPlacement(nint handle, ref WindowPlacement placement);
    [DllImport("user32.dll")] private static extern bool SetWindowPlacement(nint handle, ref WindowPlacement placement);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint handle, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint dpiContext);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint handle, int attribute, out int value, int size);
    [DllImport("kernel32.dll")] private static extern nint OpenProcess(uint access, bool inheritHandle, uint processId);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(nint process, int flags, StringBuilder path, ref int size);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint handle);
}
