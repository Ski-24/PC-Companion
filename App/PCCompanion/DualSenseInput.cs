using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;

namespace PCCompanion;

[Flags]
internal enum DualSenseDpad
{
    None = 0,
    Up = 1,
    Right = 2,
    Down = 4,
    Left = 8,
}

[Flags]
internal enum DualSenseButtons
{
    None = 0,
    Square = 1 << 0,
    Cross = 1 << 1,
    Circle = 1 << 2,
    Triangle = 1 << 3,
    L1 = 1 << 4,
    R1 = 1 << 5,
    L2 = 1 << 6,
    R2 = 1 << 7,
    Create = 1 << 8,
    Options = 1 << 9,
    L3 = 1 << 10,
    R3 = 1 << 11,
    PS = 1 << 12,
    Touchpad = 1 << 13,
    Mute = 1 << 14,
}

internal readonly record struct DualSenseGamepadFrame(byte LeftX, byte LeftY, byte RightX, byte RightY,
    byte LeftTrigger, byte RightTrigger, DualSenseDpad Dpad, DualSenseButtons Buttons)
{
    public const int StickCenter = 128;
    public const int StickDeadZone = 20;
    public const int TriggerDeadZone = 20;

    public bool IsNeutral =>
        Dpad == DualSenseDpad.None && Buttons == DualSenseButtons.None &&
        LeftTrigger <= TriggerDeadZone && RightTrigger <= TriggerDeadZone &&
        Math.Abs(LeftX - StickCenter) <= StickDeadZone && Math.Abs(LeftY - StickCenter) <= StickDeadZone &&
        Math.Abs(RightX - StickCenter) <= StickDeadZone && Math.Abs(RightY - StickCenter) <= StickDeadZone;
}

internal readonly record struct DualSenseTouchContact(int Id, int X, int Y);
internal readonly record struct DualSenseTouchFrame(
    DualSenseTouchContact? First, DualSenseTouchContact? Second, bool Clicked);

internal sealed class DualSenseInput : IDisposable
{
    private const int InputMessage = 0x00FF;
    private const int DeviceChangeMessage = 0x00FE;
    private const int DeviceArrival = 1;
    private const int DeviceRemoval = 2;
    private const uint HidType = 2;
    private const uint RawInputData = 0x10000003;
    private const uint RawDeviceInfo = 0x2000000B;
    private const uint ReceiveInBackground = 0x100;
    private const uint NotifyDeviceChanges = 0x2000;
    private const uint RemoveRegistration = 1;
    private const uint Sony = 0x054C;
    private const uint DualSense = 0x0CE6;
    private const uint DualSenseEdge = 0x0DF2;
    private const int GamepadTimeoutMs = 1500;
    private const int EnhancedTouchGraceMs = 750;
    private const int TouchActivationRetryMs = 2400;
    private const int MaxTouchActivationAttempts = 2;
    private static readonly uint HeaderSize = (uint)Marshal.SizeOf<InputHeader>();
    private static readonly uint RegistrationSize = (uint)Marshal.SizeOf<Registration>();
    private static readonly uint ListEntrySize = (uint)Marshal.SizeOf<DeviceListEntry>();

    private readonly HwndSource _window;
    private readonly Action<nint, DualSenseGamepadFrame?> _onGamepadChanged;
    private readonly Action? _onConnectionChanged;
    private readonly Action<nint, DualSenseTouchFrame?>? _onTouchChanged;
    private readonly Dictionary<nint, DeviceState?> _devices = new();
    private readonly DispatcherTimer _gamepadWatchdog = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private byte[] _inputBuffer = new byte[128];
    private int _connectedCount;
    private int _gamepadAvailableCount;
    private int _touchAvailableCount;
    private bool _gamepadEnabled;
    private bool _touchpadEnabled;
    private bool _disposed;

    public bool IsConnected => _connectedCount > 0;
    public bool IsGamepadAvailable => _gamepadAvailableCount > 0;
    public bool IsTouchpadAvailable => _touchAvailableCount > 0;

    public DualSenseInput(Action<nint, DualSenseGamepadFrame?> onGamepadChanged, Action? onConnectionChanged = null,
        Action<nint, DualSenseTouchFrame?>? onTouchChanged = null)
    {
        _onGamepadChanged = onGamepadChanged;
        _onConnectionChanged = onConnectionChanged;
        _onTouchChanged = onTouchChanged;
        _gamepadWatchdog.Tick += OnGamepadWatchdogTick;
        _window = new HwndSource(new HwndSourceParameters("PC Companion DualSense input")
        {
            ParentWindow = new nint(-3), // HWND_MESSAGE
            WindowStyle = 0,
        });
        try
        {
            _window.AddHook(WindowMessage);
            RegisterInputs(ReceiveInBackground | NotifyDeviceChanges, _window.Handle);
            SeedDeviceList();
        }
        catch
        {
            _window.Dispose();
            throw;
        }
    }

    public void SetGamepadEnabled(bool enabled)
    {
        if (_disposed || _gamepadEnabled == enabled) return;
        _gamepadEnabled = enabled;
        if (enabled) return;
        _gamepadWatchdog.Stop();
        if (!IsGamepadAvailable) return;

        _gamepadAvailableCount = 0;
        foreach (var (device, state) in _devices)
            if (state is not null) ResetGamepad(device, state);
        _onConnectionChanged?.Invoke();
    }

    public void SetTouchpadEnabled(bool enabled)
    {
        if (_disposed || _touchpadEnabled == enabled) return;
        _touchpadEnabled = enabled;
        if (enabled) return;

        bool wasAvailable = IsTouchpadAvailable;
        _touchAvailableCount = 0;
        foreach (var (device, state) in _devices)
        {
            if (state is null) continue;
            CancelTouchActivation(state);
            ResetTouch(device, state);
        }
        if (wasAvailable) _onConnectionChanged?.Invoke();
    }

    private static Registration[] Registrations(uint flags, nint target) =>
    [
        new() { UsagePage = 1, Usage = 4, Flags = flags, Target = target }, // Generic Desktop / Joystick
        new() { UsagePage = 1, Usage = 5, Flags = flags, Target = target }, // Generic Desktop / Game Pad
    ];

    private static void RegisterInputs(uint flags, nint target)
    {
        var registrations = Registrations(flags, target);
        if (!RegisterRawInputDevices(registrations, (uint)registrations.Length, RegistrationSize))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    private void SeedDeviceList()
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            uint count = 0;
            if (GetRawInputDeviceList(null, ref count, ListEntrySize) == uint.MaxValue || count == 0)
                return;
            var list = new DeviceListEntry[count];
            uint read = GetRawInputDeviceList(list, ref count, ListEntrySize);
            if (read == uint.MaxValue) continue;

            for (int i = 0; i < read; i++)
                if (list[i].Type == HidType)
                    TrackDevice(list[i].Device, notify: false);
            return;
        }
    }

    private nint WindowMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == InputMessage)
        {
            ReadInput(lParam);
        }
        else if (message == DeviceChangeMessage)
        {
            if (wParam == DeviceArrival) TrackDevice(lParam);
            else if (wParam == DeviceRemoval) RemoveDevice(lParam);
        }
        // The default window procedure performs Windows' WM_INPUT cleanup.
        return 0;
    }

    private static bool IsDualSense(nint device)
    {
        var info = new DeviceInfo { Size = (uint)Marshal.SizeOf<DeviceInfo>() };
        uint size = info.Size;
        return GetRawInputDeviceInfo(device, RawDeviceInfo, ref info, ref size) != uint.MaxValue &&
            info.Type == HidType && info.Vendor == Sony && info.Product is DualSense or DualSenseEdge &&
            info.UsagePage == 1 && info.Usage is 4 or 5;
    }

    private DeviceState? TrackDevice(nint device, bool notify = true)
    {
        if (_devices.TryGetValue(device, out var existing)) return existing;

        var state = IsDualSense(device) ? new DeviceState() : null;
        _devices.Add(device, state);
        if (state is not null && ++_connectedCount == 1 && notify)
            _onConnectionChanged?.Invoke();
        return state;
    }

    private void RemoveDevice(nint device)
    {
        if (!_devices.Remove(device, out var state) || state is null) return;

        _connectedCount--;
        bool lostTouchpad = state.HasTouchData && --_touchAvailableCount == 0;
        bool lostGamepad = state.HasGamepadData && --_gamepadAvailableCount == 0;
        CancelTouchActivation(state);
        ResetTouch(device, state);
        ResetGamepad(device, state);
        if (_connectedCount == 0 || lostTouchpad || lostGamepad) _onConnectionChanged?.Invoke();
    }

    private void ReadInput(nint handle)
    {
        uint size = (uint)_inputBuffer.Length;
        uint read = GetRawInputData(handle, RawInputData, _inputBuffer, ref size, HeaderSize);
        if (read == uint.MaxValue)
        {
            if (GetRawInputData(handle, RawInputData, null, ref size, HeaderSize) == uint.MaxValue ||
                size <= _inputBuffer.Length || size > 65536) return;
            _inputBuffer = new byte[size];
            read = GetRawInputData(handle, RawInputData, _inputBuffer, ref size, HeaderSize);
        }

        if (read < HeaderSize + 8 || read > _inputBuffer.Length) return;
        var header = MemoryMarshal.Read<InputHeader>(_inputBuffer);
        if (header.Type != HidType || header.Device == 0) return;
        var state = TrackDevice(header.Device);
        if (state is null) return;

        var hid = _inputBuffer.AsSpan((int)HeaderSize, (int)(read - HeaderSize));
        uint reportSize = BinaryPrimitives.ReadUInt32LittleEndian(hid);
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(hid[4..]);
        var reports = hid[8..];
        if (reportSize == 0 || count > reports.Length / reportSize) return;

        for (int i = 0; i < count; i++)
        {
            var report = reports.Slice(i * (int)reportSize, (int)reportSize);
            ProcessReport(header.Device, state, report);
        }
    }

    private void ProcessReport(nint device, DeviceState state, ReadOnlySpan<byte> report)
    {
        if (!TryDecodeGamepadReport(report, out var frame)) return;
        if (_touchpadEnabled) ProcessTouch(device, state, report);

        if (!_gamepadEnabled) return;
        // Requiring one released frame prevents desktop actions from an already-held control.
        if (state.GamepadFrame is null && !frame.IsNeutral) return;
        state.LastGamepadReport = Environment.TickCount64;
        if (!state.HasGamepadData)
        {
            state.HasGamepadData = true;
            if (++_gamepadAvailableCount == 1) _onConnectionChanged?.Invoke();
        }
        if (frame == state.GamepadFrame) return;
        state.GamepadFrame = frame;
        _onGamepadChanged(device, frame);
        if (!frame.IsNeutral) _gamepadWatchdog.Start();
    }

    private void OnGamepadWatchdogTick(object? sender, EventArgs e)
    {
        long now = Environment.TickCount64;
        bool active = false;
        bool wasAvailable = IsGamepadAvailable;
        foreach (var (device, state) in _devices)
        {
            if (state?.GamepadFrame is not { IsNeutral: false }) continue;
            if (now - state.LastGamepadReport < GamepadTimeoutMs)
            {
                active = true;
                continue;
            }
            _gamepadAvailableCount--;
            ResetGamepad(device, state);
        }
        if (!active) _gamepadWatchdog.Stop();
        if (wasAvailable && !IsGamepadAvailable) _onConnectionChanged?.Invoke();
    }

    private void ResetGamepad(nint device, DeviceState state)
    {
        state.HasGamepadData = false;
        if (state.GamepadFrame is null) return;
        state.GamepadFrame = null;
        _onGamepadChanged(device, null);
    }

    private void ProcessTouch(nint device, DeviceState state, ReadOnlySpan<byte> report)
    {
        long now = Environment.TickCount64;
        if (!TryDecodeTouchReport(report, out var frame))
        {
            // Basic Bluetooth reports continue to carry the D-pad but omit contacts.
            if (state.HasTouchData)
            {
                if (now - state.LastTouchReport < EnhancedTouchGraceMs) return;
                _touchAvailableCount--;
                ResetTouch(device, state);
                if (!IsTouchpadAvailable) _onConnectionChanged?.Invoke();
            }
            QueueTouchActivation(device, state, now);
            return;
        }

        state.LastTouchReport = now;
        if (!state.HasTouchData)
        {
            CancelTouchActivation(state);
            state.HasTouchData = true;
            if (++_touchAvailableCount == 1) _onConnectionChanged?.Invoke();
        }

        if (!state.TouchArmed)
        {
            // Do not turn fingers or a click already held on connection into a gesture.
            state.TouchArmed = frame.First is null && frame.Second is null && !frame.Clicked;
            if (!state.TouchArmed) return;
        }
        if (frame == state.TouchFrame) return;
        state.TouchFrame = frame;
        _onTouchChanged?.Invoke(device, frame);
    }

    private static void QueueTouchActivation(nint device, DeviceState state, long now)
    {
        if (state.TouchActivationAttempts >= MaxTouchActivationAttempts ||
            state.TouchActivationTask is { IsCompleted: false }) return;
        if (state.NextTouchActivation == 0)
        {
            // Let an already-running companion finish initializing the controller first.
            state.NextTouchActivation = now + 300;
            return;
        }
        if (now < state.NextTouchActivation) return;

        state.TouchActivationAttempts++;
        state.NextTouchActivation = now + TouchActivationRetryMs;
        state.TouchActivationCancellation?.Dispose();
        state.TouchActivationCancellation = new CancellationTokenSource();
        var cancellation = state.TouchActivationCancellation.Token;
        state.TouchActivationTask = Task.Run(() => DualSenseBluetoothTouch.Enable(device, cancellation));
    }

    private static void CancelTouchActivation(DeviceState state)
    {
        state.TouchActivationCancellation?.Cancel();
        state.TouchActivationCancellation?.Dispose();
        state.TouchActivationCancellation = null;
        state.TouchActivationAttempts = 0;
        state.NextTouchActivation = 0;
    }

    private void ResetTouch(nint device, DeviceState state)
    {
        state.HasTouchData = false;
        state.TouchArmed = false;
        if (state.TouchFrame is null) return;
        state.TouchFrame = null;
        _onTouchChanged?.Invoke(device, null);
    }

    internal static bool TryDecodeReport(ReadOnlySpan<byte> report, out DualSenseDpad pad)
    {
        bool decoded = TryDecodeGamepadReport(report, out var frame);
        pad = frame.Dpad;
        return decoded;
    }

    internal static bool TryDecodeGamepadReport(ReadOnlySpan<byte> report, out DualSenseGamepadFrame frame)
    {
        frame = default;
        int hatOffset = GetHatOffset(report);
        if (hatOffset < 0) return false;

        bool basicBluetooth = hatOffset == 5;
        int stickOffset = hatOffset == 9 ? 2 : 1;
        int triggerOffset = basicBluetooth ? 8 : stickOffset + 4;
        byte faceAndHat = report[hatOffset];
        byte shoulders = report[hatOffset + 1];
        byte systemButtons = report[hatOffset + 2];
        // The first byte carries the D-pad in its low nibble. In basic Bluetooth
        // reports the upper bits of the system button byte are a rolling counter.
        int systemMask = basicBluetooth ? 0x03 : 0x07;
        var buttons = (DualSenseButtons)((faceAndHat >> 4) | (shoulders << 4) |
            ((systemButtons & systemMask) << 12));

        byte leftTrigger = report[triggerOffset];
        byte rightTrigger = report[triggerOffset + 1];
        if (leftTrigger == 0 && (buttons & DualSenseButtons.L2) != 0) leftTrigger = byte.MaxValue;
        if (rightTrigger == 0 && (buttons & DualSenseButtons.R2) != 0) rightTrigger = byte.MaxValue;
        frame = new(report[stickOffset], report[stickOffset + 1], report[stickOffset + 2], report[stickOffset + 3],
            leftTrigger, rightTrigger, DecodeDpad(faceAndHat), buttons);
        return true;
    }

    internal static bool TryDecodeTouchReport(ReadOnlySpan<byte> report, out DualSenseTouchFrame frame)
    {
        frame = default;
        int hatOffset = GetHatOffset(report);
        if (hatOffset is < 0 or 5) return false;
        frame = DecodeTouchFrame(report, hatOffset);
        return true;
    }

    private static int GetHatOffset(ReadOnlySpan<byte> report)
    {
        if (report.IsEmpty) return -1;

        // Windows can pad a Bluetooth basic report to the full Bluetooth report size.
        return (report[0], report.Length) switch
        {
            (0x01, 64) => 8,      // USB
            (0x01, 10 or 78) => 5, // basic Bluetooth
            (0x31, 78) => 9,      // enhanced Bluetooth
            _ => -1,
        };
    }

    private static DualSenseDpad DecodeDpad(byte buttons) =>
        (buttons & 0x0F) switch
        {
            0 => DualSenseDpad.Up,
            1 => DualSenseDpad.Up | DualSenseDpad.Right,
            2 => DualSenseDpad.Right,
            3 => DualSenseDpad.Right | DualSenseDpad.Down,
            4 => DualSenseDpad.Down,
            5 => DualSenseDpad.Down | DualSenseDpad.Left,
            6 => DualSenseDpad.Left,
            7 => DualSenseDpad.Left | DualSenseDpad.Up,
            _ => DualSenseDpad.None,
        };

    private static DualSenseTouchFrame DecodeTouchFrame(ReadOnlySpan<byte> report, int hatOffset)
    {
        // Two four-byte contact records begin at offset 33 on USB or 34 on Bluetooth.
        int contactOffset = hatOffset + 25;
        return new(ReadContact(report[contactOffset..]), ReadContact(report[(contactOffset + 4)..]),
            (report[hatOffset + 2] & 0x02) != 0);
    }

    private static DualSenseTouchContact? ReadContact(ReadOnlySpan<byte> data)
    {
        if ((data[0] & 0x80) != 0) return null;
        int x = data[1] | ((data[2] & 0x0F) << 8);
        int y = (data[2] >> 4) | (data[3] << 4);
        return new(data[0] & 0x7F, x, y);
    }

    public void Dispose()
    {
        if (_disposed) return;
        SetGamepadEnabled(false);
        SetTouchpadEnabled(false);
        _disposed = true;
        var registrations = Registrations(RemoveRegistration, 0);
        RegisterRawInputDevices(registrations, (uint)registrations.Length, RegistrationSize);
        _window.Dispose();
        _devices.Clear();
        _connectedCount = 0;
    }

    private sealed class DeviceState
    {
        public bool HasGamepadData { get; set; }
        public long LastGamepadReport { get; set; }
        public DualSenseGamepadFrame? GamepadFrame { get; set; }
        public bool HasTouchData { get; set; }
        public bool TouchArmed { get; set; }
        public DualSenseTouchFrame? TouchFrame { get; set; }
        public long LastTouchReport { get; set; }
        public long NextTouchActivation { get; set; }
        public int TouchActivationAttempts { get; set; }
        public Task? TouchActivationTask { get; set; }
        public CancellationTokenSource? TouchActivationCancellation { get; set; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Registration
    {
        public ushort UsagePage, Usage;
        public uint Flags;
        public nint Target;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceListEntry
    {
        public nint Device;
        public uint Type;
    }

    // RID_DEVICE_INFO's union must retain the full size of RID_DEVICE_INFO_KEYBOARD.
    [StructLayout(LayoutKind.Explicit, Size = 32)]
    private struct DeviceInfo
    {
        [FieldOffset(0)] public uint Size;
        [FieldOffset(4)] public uint Type;
        [FieldOffset(8)] public uint Vendor;
        [FieldOffset(12)] public uint Product;
        [FieldOffset(20)] public ushort UsagePage;
        [FieldOffset(22)] public ushort Usage;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct InputHeader
    {
        public uint Type, Size;
        public nint Device;
        public nint WParam;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterRawInputDevices([In] Registration[] devices, uint count, uint size);

    [DllImport("user32.dll")]
    private static extern uint GetRawInputDeviceList([Out] DeviceListEntry[]? devices, ref uint count, uint size);

    [DllImport("user32.dll", EntryPoint = "GetRawInputDeviceInfoW")]
    private static extern uint GetRawInputDeviceInfo(nint device, uint command, ref DeviceInfo info, ref uint size);

    [DllImport("user32.dll")]
    private static extern uint GetRawInputData(nint rawInput, uint command, [Out] byte[]? data,
        ref uint size, uint headerSize);
}
