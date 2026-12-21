using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace PCCompanion;

internal sealed class DualSenseMediaControls : IDisposable
{
    private const int InitialRepeatDelay = 375;
    private const int RepeatInterval = 180;
    private const int ExtendedKey = 1;
    private const int KeyUp = 2;
    private static readonly HashSet<string> BrowserProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "arc", "zen",
        "librewolf", "waterfox", "chromium", "floorp", "thorium", "sidekick",
    };

    private readonly Action _onConnectionChanged;
    private readonly DispatcherTimer _repeatTimer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private readonly Dictionary<nint, HeldDirection> _heldDirections = new();
    private readonly DualSenseTouchpad _touchpad = new();
    private DualSenseInput? _input;

    public DualSenseMediaControls(Action onConnectionChanged)
    {
        _onConnectionChanged = onConnectionChanged;
        _repeatTimer.Tick += (_, _) => RepeatHeldDirections();
    }

    public bool DpadEnabled { get; private set; }
    public bool TouchpadEnabled { get; private set; }
    public bool IsConnected => _input?.IsConnected == true;
    public bool IsTouchAvailable => _input?.IsTouchpadAvailable == true;

    public bool SetEnabled(bool dpad, bool touchpad)
    {
        if (!dpad && !touchpad)
        {
            Dispose();
            return true;
        }

        try
        {
            _input ??= new DualSenseInput(OnDirectionChanged, _onConnectionChanged, _touchpad.Update);
            if (!dpad)
            {
                _repeatTimer.Stop();
                _heldDirections.Clear();
            }
            if (!touchpad) _touchpad.Reset();
            DpadEnabled = dpad;
            TouchpadEnabled = touchpad;
            _input.SetTouchpadEnabled(touchpad);
            return true;
        }
        catch (Exception ex)
        {
            Logger.Log($"DualSense: couldn't configure input: {ex.Message}");
            return false;
        }
    }

    private void OnDirectionChanged(nint device, DualSenseDpad direction)
    {
        if (!DpadEnabled) return;
        if (direction == DualSenseDpad.None)
        {
            _heldDirections.Remove(device);
            StopTimerIfIdle();
            return;
        }

        ushort key = GetArrowKey(direction);
        if (key == 0)
        {
            // A diagonal can happen while rolling across the D-pad. Suppress it
            // without treating the previous cardinal direction as a new press.
            if (_heldDirections.TryGetValue(device, out var held)) held.NextRepeat = long.MaxValue;
            return;
        }

        if (_heldDirections.TryGetValue(device, out var current) && current.Key == key)
        {
            if (current.NextRepeat == long.MaxValue)
                current.NextRepeat = Environment.TickCount64 + InitialRepeatDelay;
            return;
        }

        var target = GetForegroundBrowser();
        _heldDirections[device] = new HeldDirection(key, target,
            Environment.TickCount64 + InitialRepeatDelay);
        if (target == 0) return;

        TapArrow(target, key);
        _repeatTimer.Start();
    }

    private void RepeatHeldDirections()
    {
        long now = Environment.TickCount64;
        nint foreground = GetForegroundWindow();
        foreach (var held in _heldDirections.Values)
        {
            if (held.Target != foreground) held.Target = 0;
            if (held.Target == 0 || held.NextRepeat > now) continue;

            TapArrow(held.Target, held.Key);
            held.NextRepeat = now + RepeatInterval;
        }
        StopTimerIfIdle();
    }

    private void StopTimerIfIdle()
    {
        if (!_heldDirections.Values.Any(held => held.Target != 0)) _repeatTimer.Stop();
    }

    private static ushort GetArrowKey(DualSenseDpad direction) => direction switch
    {
        DualSenseDpad.Left => 0x25,
        DualSenseDpad.Up => 0x26,
        DualSenseDpad.Right => 0x27,
        DualSenseDpad.Down => 0x28,
        _ => 0,
    };

    private static nint GetForegroundBrowser()
    {
        nint window = GetForegroundWindow();
        if (GetWindowThreadProcessId(window, out uint pid) == 0) return 0;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            return BrowserProcesses.Contains(process.ProcessName) ? window : 0;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return 0;
        }
    }

    private static void TapArrow(nint target, ushort key)
    {
        if (target != GetForegroundWindow() || IsDown(0x10) || IsDown(0x11) ||
            IsDown(0x12) || IsDown(0x5B) || IsDown(0x5C) || IsDown(key)) return;

        Input[] events =
        [
            new() { Type = 1, Data = new() { Keyboard = new() { VirtualKey = key, Flags = ExtendedKey } } },
            new() { Type = 1, Data = new() { Keyboard = new() { VirtualKey = key, Flags = ExtendedKey | KeyUp } } },
        ];
        SendInput((uint)events.Length, events, Marshal.SizeOf<Input>());
    }

    private static bool IsDown(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;

    public void Dispose()
    {
        _repeatTimer.Stop();
        _heldDirections.Clear();
        _touchpad.Reset();
        var input = _input;
        _input = null;
        DpadEnabled = TouchpadEnabled = false;
        input?.Dispose();
    }

    private sealed class HeldDirection(ushort key, nint target, long nextRepeat)
    {
        public ushort Key { get; } = key;
        public nint Target { get; set; } = target;
        public long NextRepeat { get; set; } = nextRepeat;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputData Data;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputData
    {
        [FieldOffset(0)] public KeyboardInput Keyboard;
        [FieldOffset(0)] public MouseInput Mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort VirtualKey, Scan;
        public uint Flags, Time;
        public nuint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int X, Y;
        public uint MouseData, Flags, Time;
        public nuint ExtraInfo;
    }

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint pid);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, Input[] events, int size);
}
