using System.Runtime.InteropServices;

namespace PCCompanion;

internal sealed class DualSenseTouchpad
{
    private const int TapDurationMs = 220;
    private const int PointerSlop = 12;
    private const double PointerScale = 0.6;
    private const double WheelScale = 0.75;
    private const int MinimumWheelDelta = 8;
    private const uint MouseMove = 0x0001;
    private const uint LeftDown = 0x0002;
    private const uint LeftUp = 0x0004;
    private const uint VerticalWheel = 0x0800;
    private const uint HorizontalWheel = 0x1000;
    private static readonly int InputSize = Marshal.SizeOf<MouseInput>();

    internal enum Gesture { Move, Scroll, Click }

    private readonly Dictionary<nint, SurfaceState> _devices = new();
    private readonly Action<Gesture, int, int> _send;

    public DualSenseTouchpad() : this(SendGesture) { }

    internal DualSenseTouchpad(Action<Gesture, int, int> send) => _send = send;

    public void Reset() => _devices.Clear();

    public void Update(nint device, DualSenseTouchFrame? frame)
    {
        if (frame is not { } touch)
        {
            _devices.Remove(device);
            return;
        }

        var first = touch.First ?? touch.Second;
        var second = touch.First is null ? null : touch.Second;
        if (second is { } b && first is { } a)
        {
            // Report slots can swap as the fingers move. Their IDs track continuity.
            if (a.Id > b.Id) (first, second) = (b, a);
            else if (a.Id == b.Id)
            {
                _devices.Remove(device);
                return;
            }
        }

        if (!_devices.TryGetValue(device, out var state))
            _devices.Add(device, state = new SurfaceState());

        if (!state.Armed)
        {
            // Stay quiet if the controller is enabled or reconnects during a gesture.
            state.Armed = first is null && !touch.Clicked;
            return;
        }

        if (touch.Clicked)
        {
            state.CanTap = false;
            if (!state.Clicked && second is null) _send(Gesture.Click, 0, 0);
        }

        bool sameContacts = first?.Id == state.First?.Id && second?.Id == state.Second?.Id;
        if (!sameContacts)
        {
            if (first is null && state.CanTap && Environment.TickCount64 - state.TapStarted <= TapDurationMs)
                _send(Gesture.Click, 0, 0);

            state.CanTap = first is not null && second is null && state.First is null &&
                !touch.Clicked && !state.Clicked;
            state.TapStarted = Environment.TickCount64;
            state.PointerOrigin = first.GetValueOrDefault();
            state.PointerMoving = false;
            state.RemainderX = state.RemainderY = 0;
        }
        else if (first is { } current && state.First is { } previous)
        {
            int dx = current.X - previous.X;
            int dy = current.Y - previous.Y;
            if (second is { } secondCurrent && state.Second is { } secondPrevious)
            {
                // Wheel signs make the content follow the fingers, like a touchpad.
                double scrollX = -(dx + secondCurrent.X - secondPrevious.X) * 0.5;
                double scrollY = (dy + secondCurrent.Y - secondPrevious.Y) * 0.5;
                EmitDelta(state, Gesture.Scroll, scrollX * WheelScale, scrollY * WheelScale, MinimumWheelDelta);
            }
            else
            {
                if (!state.PointerMoving)
                {
                    dx = current.X - state.PointerOrigin.X;
                    dy = current.Y - state.PointerOrigin.Y;
                    state.PointerMoving = dx * dx + dy * dy >= PointerSlop * PointerSlop;
                }
                if (state.PointerMoving)
                {
                    state.CanTap = false;
                    EmitDelta(state, Gesture.Move, dx * PointerScale, dy * PointerScale, 1);
                }
            }
        }

        state.First = first;
        state.Second = second;
        state.Clicked = touch.Clicked;
    }

    private void EmitDelta(SurfaceState state, Gesture gesture, double dx, double dy, int minimum)
    {
        state.RemainderX += dx;
        state.RemainderY += dy;
        int x = Math.Abs(state.RemainderX) >= minimum ? (int)state.RemainderX : 0;
        int y = Math.Abs(state.RemainderY) >= minimum ? (int)state.RemainderY : 0;
        if (x == 0 && y == 0) return;

        state.RemainderX -= x;
        state.RemainderY -= y;
        _send(gesture, x, y);
    }

    private static void SendGesture(Gesture gesture, int x, int y)
    {
        if (gesture == Gesture.Click)
        {
            if ((GetAsyncKeyState(0x01) & 0x8000) == 0)
                SendInput(2, [MouseInput.WithFlags(LeftDown), MouseInput.WithFlags(LeftUp)], InputSize);
            return;
        }

        if (gesture == Gesture.Move)
        {
            var input = MouseInput.WithFlags(MouseMove);
            input.X = x;
            input.Y = y;
            SendInput(1, ref input, InputSize);
            return;
        }

        // A wheel event can carry data for only one axis.
        if (y != 0)
        {
            var input = MouseInput.WithFlags(VerticalWheel, y);
            SendInput(1, ref input, InputSize);
        }
        if (x != 0)
        {
            var input = MouseInput.WithFlags(HorizontalWheel, x);
            SendInput(1, ref input, InputSize);
        }
    }

    private sealed class SurfaceState
    {
        public bool Armed, Clicked, CanTap, PointerMoving;
        public long TapStarted;
        public DualSenseTouchContact? First, Second;
        public DualSenseTouchContact PointerOrigin;
        public double RemainderX, RemainderY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        // INPUT's mouse member is the largest union member.
        // Explicit alignment places the mouse member at offset 8 on x64.
        public uint Type;
        public MouseData Data;

        public int X { set => Data.X = value; }
        public int Y { set => Data.Y = value; }

        public static MouseInput WithFlags(uint flags, int wheelDelta = 0) =>
            new() { Data = new() { Flags = flags, WheelDelta = unchecked((uint)wheelDelta) } };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseData
    {
        public int X, Y;
        public uint WheelDelta, Flags, Time;
        public nuint ExtraInfo;
    }

    [DllImport("user32.dll")] private static extern uint SendInput(uint count, ref MouseInput input, int size);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, [In] MouseInput[] inputs, int size);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
}
