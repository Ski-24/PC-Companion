using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace PCCompanion;

internal sealed class DualSenseGopherControls : IDisposable
{
    private const int InitialRepeatDelay = 375;
    private const int RepeatInterval = 180;
    private const int BumperChordWindow = 150;
    private const DualSenseButtons SpeedButtons = DualSenseButtons.L1 | DualSenseButtons.R1;
    // Gopher360 v0.986's medium, high, and low ratios at the DualSense baseline.
    private static readonly double[] CursorSpeeds = [1000, 1800, 800];
    private const double ScrollSpeed = 2400;
    private const uint MouseMove = 0x0001;
    private const uint VerticalWheel = 0x0800;
    private const uint HorizontalWheel = 0x1000;
    private const uint ExtendedKey = 1;
    private const uint KeyUp = 2;
    private static readonly int InputSize = Marshal.SizeOf<Input>();
    private static readonly (DualSenseButtons Button, int VirtualKey, uint Down, uint Up)[] MouseButtons =
    [
        (DualSenseButtons.Cross, 0x01, 0x0002, 0x0004),
        (DualSenseButtons.Square, 0x02, 0x0008, 0x0010),
        (DualSenseButtons.L3, 0x04, 0x0020, 0x0040),
    ];
    private static readonly (DualSenseButtons Button, ushort VirtualKey, bool Extended)[] ShortcutButtons =
    [
        (DualSenseButtons.Circle, 0x0D, false),    // Enter
        (DualSenseButtons.Options, 0x5B, true),    // Windows
        (DualSenseButtons.R3, 0x71, false),        // F2
        (DualSenseButtons.Create, 0xA8, true),     // Browser Refresh
    ];
    private static readonly (DualSenseDpad Direction, ushort VirtualKey)[] Arrows =
    [
        (DualSenseDpad.Left, 0x25),
        (DualSenseDpad.Up, 0x26),
        (DualSenseDpad.Right, 0x27),
        (DualSenseDpad.Down, 0x28),
    ];

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly Dictionary<nint, DeviceState> _devices = new();
    private DualSenseButtons _heldMouseButtons;
    private int _cursorSpeedIndex;
    private long _lastTick;

    public DualSenseGopherControls() => _timer.Tick += (_, _) => Tick();

    public void Update(nint device, DualSenseGamepadFrame? gamepad)
    {
        if (gamepad is not { } current)
        {
            _devices.Remove(device);
            UpdateMouseButtons();
            UpdateTimer();
            return;
        }
        if (!_devices.TryGetValue(device, out var state))
        {
            // After a reset or reconnect, wait for the controls to return to rest.
            if (current.IsNeutral) _devices.Add(device, new DeviceState(current));
            return;
        }

        var previous = state.Frame;
        state.Frame = current;
        nint target = GetForegroundWindow();
        UpdateBumpers(state, previous.Buttons, target);
        UpdateMouseButtons();
        var pressed = current.Buttons & ~previous.Buttons;
        foreach (var (button, key, extended) in ShortcutButtons)
        {
            if ((pressed & button) != 0)
                TapKey(target, key, extended);
        }

        foreach (var (direction, key) in Arrows)
            UpdateRepeat(state, key, extended: true, (current.Dpad & direction) != 0,
                (previous.Dpad & direction) != 0, target);
        UpdateRepeat(state, 0x20, extended: false, current.LeftTrigger > DualSenseGamepadFrame.TriggerDeadZone,
            previous.LeftTrigger > DualSenseGamepadFrame.TriggerDeadZone, target);
        UpdateRepeat(state, 0x08, extended: false, current.RightTrigger > DualSenseGamepadFrame.TriggerDeadZone,
            previous.RightTrigger > DualSenseGamepadFrame.TriggerDeadZone, target);
        UpdateTimer();
    }

    private void UpdateBumpers(DeviceState state, DualSenseButtons previous, nint target)
    {
        var buttons = state.Frame.Buttons & SpeedButtons;
        if (buttons == (previous & SpeedButtons)) return;

        if (buttons == SpeedButtons)
        {
            state.SpeedChord = true;
            state.PendingBumper = DualSenseButtons.None;
            _cursorSpeedIndex = (_cursorSpeedIndex + 1) % CursorSpeeds.Length;
            return;
        }

        if (state.SpeedChord)
        {
            // The last bumper from a chord should not send a browser shortcut.
            state.SpeedChord = buttons != DualSenseButtons.None;
            return;
        }

        if (state.PendingBumper != DualSenseButtons.None)
            DispatchBumper(state);
        if (buttons == DualSenseButtons.None) return;

        // Let both bumper presses arrive before sending Browser Back or Forward.
        state.PendingBumper = buttons;
        state.BumperTarget = target;
        state.BumperDeadline = Environment.TickCount64 + BumperChordWindow;
    }

    private static void DispatchBumper(DeviceState state)
    {
        ushort key = state.PendingBumper == DualSenseButtons.L1 ? (ushort)0xA6 : (ushort)0xA7;
        TapKey(state.BumperTarget, key, extended: true);
        state.PendingBumper = DualSenseButtons.None;
    }

    private void UpdateRepeat(DeviceState state, ushort key, bool extended, bool down, bool previous, nint target)
    {
        if (down == previous) return;
        if (!down)
        {
            state.Repeats.Remove(key);
            return;
        }
        if (TapKey(target, key, extended))
            state.Repeats[key] = new(target, extended, Environment.TickCount64 + InitialRepeatDelay);
    }

    private void UpdateMouseButtons()
    {
        DualSenseButtons requested = 0;
        foreach (var device in _devices.Values)
            requested |= device.Frame.Buttons;

        foreach (var (button, key, down, up) in MouseButtons)
        {
            bool held = (_heldMouseButtons & button) != 0;
            if ((requested & button) == 0)
            {
                if (held && SendMouse(up))
                    _heldMouseButtons &= ~button;
            }
            else if (!held && !IsDown(key) && SendMouse(down))
            {
                _heldMouseButtons |= button;
            }
        }
    }

    private void UpdateTimer()
    {
        bool active = _heldMouseButtons != 0 || _devices.Values.Any(state => state.NeedsTicks);
        if (active && !_timer.IsEnabled)
        {
            _lastTick = Environment.TickCount64;
            _timer.Start();
        }
        else if (!active)
        {
            _timer.Stop();
        }
    }

    private void Tick()
    {
        long now = Environment.TickCount64;
        double elapsed = Math.Clamp(now - _lastTick, 0, 32) / 1000.0;
        _lastTick = now;
        nint foreground = GetForegroundWindow();
        foreach (var state in _devices.Values)
        {
            if (state.PendingBumper != DualSenseButtons.None && now >= state.BumperDeadline)
                DispatchBumper(state);
            MoveSticks(state, elapsed);
            foreach (var (key, repeat) in state.Repeats)
            {
                if (repeat.Target != foreground)
                {
                    // A held D-pad or trigger must be released before it can affect a new app.
                    repeat.Target = 0;
                }
                else if (repeat.Target != 0 && now >= repeat.NextTick)
                {
                    TapKey(repeat.Target, key, repeat.Extended);
                    repeat.NextTick = now + RepeatInterval;
                }
            }
        }
        if (_heldMouseButtons != 0) UpdateMouseButtons();
        UpdateTimer();
    }

    private void MoveSticks(DeviceState state, double elapsed)
    {
        var frame = state.Frame;
        double cursorDistance = CursorSpeeds[_cursorSpeedIndex] * elapsed;
        int dx = TakeDelta(ref state.CursorX, frame.LeftX, cursorDistance);
        int dy = TakeDelta(ref state.CursorY, frame.LeftY, cursorDistance);
        if (dx != 0 || dy != 0) SendMouse(MouseMove, x: dx, y: dy);
        int wheelX = TakeDelta(ref state.WheelX, frame.RightX, ScrollSpeed * elapsed);
        int wheelY = TakeDelta(ref state.WheelY, frame.RightY, ScrollSpeed * elapsed);
        if (wheelX != 0) SendMouse(HorizontalWheel, data: wheelX);
        if (wheelY != 0) SendMouse(VerticalWheel, data: -wheelY);
    }

    private static int TakeDelta(ref double remainder, byte axis, double scale)
    {
        int position = axis - DualSenseGamepadFrame.StickCenter;
        int magnitude = Math.Abs(position);
        if (magnitude <= DualSenseGamepadFrame.StickDeadZone)
        {
            remainder = 0;
            return 0;
        }
        double force = (magnitude - DualSenseGamepadFrame.StickDeadZone) /
            (double)(127 - DualSenseGamepadFrame.StickDeadZone);
        remainder += Math.Sign(position) * Math.Min(1, force * force) * scale;
        int pixels = (int)remainder;
        remainder -= pixels;
        return pixels;
    }

    internal static bool StepVideoVolume(nint target, bool up) =>
        TapKey(target, up ? (ushort)0x26 : (ushort)0x28, extended: true);

    private static bool TapKey(nint target, ushort key, bool extended)
    {
        if (target == 0 || target != GetForegroundWindow() || IsDown(key) ||
            IsDown(0x10) || IsDown(0x11) || IsDown(0x12) || IsDown(0x5B) || IsDown(0x5C))
            return false;

        uint flags = extended ? ExtendedKey : 0;
        return SendInput(2, [Input.Keyboard(key, flags), Input.Keyboard(key, flags | KeyUp)], InputSize) == 2;
    }

    private static bool SendMouse(uint flags, int data = 0, int x = 0, int y = 0)
    {
        var input = new Input { Data = new() { Mouse = new()
        {
            X = x, Y = y, Data = unchecked((uint)data), Flags = flags,
        } } };
        return SendInput(1, ref input, InputSize) == 1;
    }

    private static bool IsDown(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;

    public void Reset()
    {
        _devices.Clear();
        UpdateMouseButtons();
        UpdateTimer();
    }

    public void Dispose()
    {
        Reset();
        _timer.Stop();
    }

    private sealed class DeviceState(DualSenseGamepadFrame frame)
    {
        public DualSenseGamepadFrame Frame { get; set; } = frame;
        public Dictionary<ushort, RepeatState> Repeats { get; } = new();
        public DualSenseButtons PendingBumper;
        public nint BumperTarget;
        public long BumperDeadline;
        public bool SpeedChord;
        public double CursorX, CursorY, WheelX, WheelY;
        public bool NeedsTicks =>
            PendingBumper != DualSenseButtons.None ||
            Math.Abs(Frame.LeftX - DualSenseGamepadFrame.StickCenter) > DualSenseGamepadFrame.StickDeadZone ||
            Math.Abs(Frame.LeftY - DualSenseGamepadFrame.StickCenter) > DualSenseGamepadFrame.StickDeadZone ||
            Math.Abs(Frame.RightX - DualSenseGamepadFrame.StickCenter) > DualSenseGamepadFrame.StickDeadZone ||
            Math.Abs(Frame.RightY - DualSenseGamepadFrame.StickCenter) > DualSenseGamepadFrame.StickDeadZone ||
            Repeats.Values.Any(repeat => repeat.Target != 0);
    }

    private sealed class RepeatState(nint target, bool extended, long nextTick)
    {
        public nint Target { get; set; } = target;
        public bool Extended { get; } = extended;
        public long NextTick { get; set; } = nextTick;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputData Data;

        public static Input Keyboard(ushort key, uint flags) =>
            new() { Type = 1, Data = new() { Keyboard = new() { VirtualKey = key, Flags = flags } } };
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
        public uint Data, Flags, Time;
        public nuint ExtraInfo;
    }

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, ref Input input, int size);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, [In] Input[] input, int size);
}
