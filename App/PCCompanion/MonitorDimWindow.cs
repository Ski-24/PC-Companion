using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace PCCompanion;

// A native layered window uses one constant alpha across the display and never takes focus.
internal sealed class MonitorDimWindow : IDisposable
{
    private const uint LayeredTransparentToolNoActivate = 0x00080000 | 0x20 | 0x80 | 0x08000000;
    private const uint Popup = 0x80000000;
    private const uint UseAlpha = 2;
    private const uint NoActivate = 0x10;
    private const uint ShowWindow = 0x40;
    private const uint KeepPositionAndSize = 0x1 | 0x2;
    private const uint PreviousInZOrder = 3;
    private const int ExtendedStyle = -20;
    private const int TopmostStyle = 8;
    private const int BlackBrush = 4;
    private const string WindowClass = "PCCompanion.MonitorDim";
    private static readonly nint Topmost = -1;
    private static readonly WindowProcedure WindowProc = DefWindowProc;
    private static readonly Lazy<ushort> RegisteredClass = new(() =>
    {
        var windowClass = new WindowClassInfo
        {
            Procedure = Marshal.GetFunctionPointerForDelegate(WindowProc),
            Instance = GetModuleHandle(null),
            Background = GetStockObject(BlackBrush),
            ClassName = WindowClass,
        };
        return RegisterClass(ref windowClass);
    });

    private nint _handle;
    private Rectangle _bounds;
    public int Level { get; private set; }

    public bool Apply(Rectangle bounds, int level)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) return false;
        if (_handle == 0)
        {
            if (RegisteredClass.Value == 0) return LogFailure("registering window class");
            _handle = CreateWindowEx(LayeredTransparentToolNoActivate, WindowClass, null,
                Popup, bounds.X, bounds.Y, bounds.Width, bounds.Height,
                0, 0, GetModuleHandle(null), 0);
            if (_handle == 0) return LogFailure("creating window");
        }

        if (bounds != _bounds)
        {
            if (!SetWindowPos(_handle, Topmost, bounds.X, bounds.Y, bounds.Width, bounds.Height, NoActivate))
                return LogFailure("positioning window");
            _bounds = bounds;
        }

        if (level == Level) return true;
        byte alpha = (byte)Math.Round(255 * 0.85 * (level / 100.0));
        if (!SetLayeredWindowAttributes(_handle, 0, alpha, UseAlpha))
            return LogFailure("setting dim level");
        if (Level == 0 &&
            !SetWindowPos(_handle, Topmost, 0, 0, 0, 0, NoActivate | KeepPositionAndSize | ShowWindow))
            return LogFailure("showing window");
        Level = level;
        return true;
    }

    public void KeepOnTop()
    {
        // Raise only when an overlapping topmost window has moved above this layer.
        // Ignore this app's other dim layers, which cover separate display rectangles.
        for (var window = GetWindow(_handle, PreviousInZOrder); window != 0;
             window = GetWindow(window, PreviousInZOrder))
        {
            if ((GetWindowLong(window, ExtendedStyle) & TopmostStyle) == 0 ||
                !IsWindowVisible(window) || !GetWindowRect(window, out var rect) ||
                !_bounds.IntersectsWith(Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom)))
                continue;

            SetWindowPos(_handle, Topmost, 0, 0, 0, 0, NoActivate | KeepPositionAndSize);
            return;
        }
    }

    public void Dispose()
    {
        if (_handle != 0) DestroyWindow(_handle);
        _handle = 0;
        Level = 0;
    }

    private static bool LogFailure(string operation)
    {
        Logger.Log($"Per-display dim failed while {operation} (Win32 {Marshal.GetLastWin32Error()})");
        return false;
    }

    // Observe foreground and shell-window changes so menus and newly topmost windows
    // can be covered without a timer continuously rewriting the desktop's z-order.
    internal sealed class WindowEvents : IDisposable
    {
        private const uint Foreground = 3;
        private const uint ObjectShow = 0x8002;
        private const uint ObjectReorder = 0x8004;
        private const uint ObjectLocationChange = 0x800B;
        private readonly Dispatcher _dispatcher;
        private readonly Action _refresh;
        private readonly WinEventCallback _callback;
        private readonly nint[] _hooks;
        private readonly DispatcherTimer _zOrderCheck;
        private DispatcherOperation? _pending;

        public WindowEvents(Dispatcher dispatcher, Action refresh)
        {
            _dispatcher = dispatcher;
            _refresh = refresh;
            _callback = OnEvent;
            _hooks = [Hook(Foreground, Foreground), Hook(ObjectShow, ObjectReorder),
                Hook(ObjectLocationChange, ObjectLocationChange)];
            // Some same-band z-order changes do not emit an observable WinEvent.
            _zOrderCheck = new DispatcherTimer(TimeSpan.FromMilliseconds(125),
                DispatcherPriority.Background, (_, _) => _refresh(), _dispatcher);
        }

        private nint Hook(uint first, uint last) =>
            SetWinEventHook(first, last, 0, _callback, 0, 0, 0);

        private void OnEvent(nint hook, uint type, nint window, int objectId, int childId, uint thread, uint time)
        {
            if (objectId != 0 || childId != 0 || _pending is not null) return;
            if (type != Foreground && type != ObjectReorder &&
                (window == 0 || (GetWindowLong(window, ExtendedStyle) & TopmostStyle) == 0))
                return;
            _pending = _dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
            {
                _pending = null;
                _refresh();
            }));
        }

        public void Dispose()
        {
            _zOrderCheck.Stop();
            foreach (nint hook in _hooks)
                if (hook != 0) UnhookWinEvent(hook);
            _pending?.Abort();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClassInfo
    {
        public uint Style;
        public nint Procedure;
        public int ClassExtra, WindowExtra;
        public nint Instance, Icon, Cursor, Background;
        public string? MenuName;
        public string ClassName;
    }

    private delegate void WinEventCallback(nint hook, uint type, nint window,
        int objectId, int childId, uint thread, uint time);
    private delegate nint WindowProcedure(nint window, uint message, nint wParam, nint lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandle(string? name);
    [DllImport("gdi32.dll")] private static extern nint GetStockObject(int objectType);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClass(ref WindowClassInfo windowClass);
    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")]
    private static extern nint DefWindowProc(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowEx(uint exStyle, string className, string? title, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetLayeredWindowAttributes(nint window, uint color, byte alpha, uint flags);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(nint window, int index);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint window, uint command);
    [DllImport("user32.dll")]
    private static extern nint SetWinEventHook(uint first, uint last, nint module, WinEventCallback callback,
        uint process, uint thread, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(nint hook);
}
