using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace PCCompanion;

internal static class DualSenseBluetoothTouch
{
    private const uint RawDeviceName = 0x20000007;
    private const uint ShareReadAndWrite = 3;
    private const uint OpenExisting = 3;
    private const uint OverlappedIo = 0x40000000;
    private const uint GetHidFeature = 0x000B0192; // IOCTL_HID_GET_FEATURE
    private const int HidSuccess = 0x00110000;
    private const int IoPending = 997;
    private const int TimeoutMs = 1600;
    private const byte CalibrationReport = 0x05;

    public static void Enable(nint device, CancellationToken cancellation)
    {
        // The raw-input device ID is currently from a standard Sony Bluetooth report.
        // Open that same collection with shared access and no read/write permission:
        // the GET_FEATURE IOCTL allows FILE_ANY_ACCESS and does not modify HID settings.
        if (cancellation.IsCancellationRequested || GetPath(device) is not { } path) return;
        using var handle = CreateFile(path, 0, ShareReadAndWrite, 0, OpenExisting, OverlappedIo, 0);
        if (handle.IsInvalid || !HidD_GetPreparsedData(handle, out nint data)) return;
        HidCaps caps;
        try
        {
            if (HidP_GetCaps(data, out caps) != HidSuccess) return;
        }
        finally
        {
            HidD_FreePreparsedData(data);
        }

        // Use the collection's maximum feature report length as required by Windows.
        // The Bluetooth calibration report itself is at least 41 bytes (includes its ID).
        if (cancellation.IsCancellationRequested || caps.FeatureReportLength < 41) return;
        RequestCalibration(handle, caps.FeatureReportLength, cancellation);
    }

    private static string? GetPath(nint device)
    {
        uint chars = 0;
        if (GetRawInputDeviceInfo(device, RawDeviceName, null, ref chars) == uint.MaxValue ||
            chars is 0 or > 4096) return null;
        var path = new StringBuilder((int)chars);
        return GetRawInputDeviceInfo(device, RawDeviceName, path, ref chars) == uint.MaxValue ||
            path.Length == 0 ? null : path.ToString();
    }

    private static void RequestCalibration(SafeFileHandle handle, int length, CancellationToken cancellation)
    {
        var report = new byte[length];
        report[0] = CalibrationReport;
        using var completed = new EventWaitHandle(false, EventResetMode.ManualReset);
        nint operations = Marshal.AllocHGlobal(Marshal.SizeOf<Overlapped>());
        var pinned = GCHandle.Alloc(report, GCHandleType.Pinned);
        try
        {
            Marshal.StructureToPtr(new Overlapped { Event = completed.SafeWaitHandle.DangerousGetHandle() },
                operations, false);
            nint buffer = pinned.AddrOfPinnedObject();
            if (DeviceIoControl(handle, GetHidFeature, buffer, (uint)length, buffer, (uint)length,
                    out _, operations) || Marshal.GetLastWin32Error() != IoPending) return;

            long deadline = Environment.TickCount64 + TimeoutMs;
            while (!completed.WaitOne(50))
            {
                if (!cancellation.IsCancellationRequested && Environment.TickCount64 < deadline) continue;
                CancelIoEx(handle, operations);
                break;
            }
            // The OS owns the buffer and OVERLAPPED until completion, even after cancellation.
            // This wait takes place only on the worker. Raw Input remains active throughout.
            GetOverlappedResult(handle, operations, out _, true);
        }
        finally
        {
            pinned.Free();
            Marshal.FreeHGlobal(operations);
        }
    }

    [StructLayout(LayoutKind.Explicit, Size = 64)]
    private struct HidCaps
    {
        [FieldOffset(8)] public ushort FeatureReportLength;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Overlapped
    {
        public nint Internal;
        public nint InternalHigh;
        public uint Offset;
        public uint OffsetHigh;
        public nint Event;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetRawInputDeviceInfoW")]
    private static extern uint GetRawInputDeviceInfo(nint device, uint command, StringBuilder? data, ref uint size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateFileW", SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, nint security,
        uint disposition, uint flags, nint template);

    [DllImport("hid.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_GetPreparsedData(SafeFileHandle handle, out nint data);

    [DllImport("hid.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_FreePreparsedData(nint data);

    [DllImport("hid.dll")]
    private static extern int HidP_GetCaps(nint data, out HidCaps caps);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, nint input,
        uint inputLength, nint output, uint outputLength, out uint returned, nint overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CancelIoEx(SafeFileHandle handle, nint overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetOverlappedResult(SafeFileHandle handle, nint overlapped, out uint bytes,
        [MarshalAs(UnmanagedType.Bool)] bool wait);
}
