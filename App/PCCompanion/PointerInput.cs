using System.Runtime.InteropServices;

namespace PCCompanion;

// Shared SendInput declarations for the existing touchpad and the Watch.
internal static class PointerInput
{
    internal const uint MouseMove = 0x0001;
    internal const uint LeftDown = 0x0002;
    internal const uint LeftUp = 0x0004;
    internal const uint VerticalWheel = 0x0800;
    internal const uint HorizontalWheel = 0x1000;
    internal static readonly int InputSize = Marshal.SizeOf<MouseInput>();

    public static bool Send(string action, int x, int y)
    {
        if (action is "click" or "right")
        {
            bool right = action == "right";
            if ((GetAsyncKeyState(right ? 2 : 1) & 0x8000) != 0) return false;
            var down = MouseInput.WithFlags(right ? 0x08u : LeftDown);
            var up = MouseInput.WithFlags(right ? 0x10u : LeftUp);
            uint sent = SendInput(2, [down, up], InputSize);
            if (sent == 1) SendInput(1, ref up, InputSize);
            return sent == 2;
        }
        if (action == "down" && (GetAsyncKeyState(1) & 0x8000) != 0) return false;
        uint flags = action switch
        {
            "move" => MouseMove, "down" => LeftDown, "up" => LeftUp,
            "scroll" => VerticalWheel, _ => 0
        };
        if (flags == 0) return false;
        var input = MouseInput.WithFlags(flags, action == "scroll" ? y : 0);
        if (action == "move") { input.X = x; input.Y = y; }
        return SendInput(1, ref input, InputSize) == 1;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MouseInput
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
    internal struct MouseData
    {
        public int X, Y;
        public uint WheelDelta, Flags, Time;
        public nuint ExtraInfo;
    }

    [DllImport("user32.dll")] internal static extern uint SendInput(uint count, ref MouseInput input, int size);
    [DllImport("user32.dll")] internal static extern uint SendInput(uint count, [In] MouseInput[] inputs, int size);
    [DllImport("user32.dll")] internal static extern short GetAsyncKeyState(int key);
}
