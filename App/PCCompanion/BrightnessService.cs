using System.Management;
using System.Runtime.InteropServices;

namespace PCCompanion;

// Hardware brightness via DDC/CI or the internal panel's WMI brightness provider.
static class BrightnessService
{
    private const byte BrightnessCode = 0x10;
    private const byte BacklightCode = 0x13;
    private static readonly object Sync = new();

    public static int Get() => Get(HdrDetector.Primary());

    public static int Get(DisplayMonitor? monitor)
    {
        if (monitor is null || !monitor.CanAddress) return -1;
        lock (Sync)
        {
            try
            {
                int level = WithPhysicalMonitor(monitor, ReadDdc, -1);
                return level >= 0 ? level : ReadWmi(monitor.Id);
            }
            catch (Exception ex) { Logger.Log($"Brightness read on {monitor.SourceName}: {ex.Message}"); }
        }
        return -1;
    }

    public static bool Set(string displayId, int percent)
    {
        percent = Math.Clamp(percent, 0, 100);
        lock (Sync)
        {
            var monitor = HdrDetector.Find(displayId);
            if (monitor is null || !monitor.CanAddress) return false;
            try
            {
                return WithPhysicalMonitor(monitor, handle => WriteDdc(handle, percent), false)
                    || WriteWmi(monitor.Id, percent);
            }
            catch (Exception ex) { Logger.Log($"Brightness write on {monitor.SourceName}: {ex.Message}"); }
        }
        return false;
    }

    private static T WithPhysicalMonitor<T>(DisplayMonitor monitor, Func<nint, T> action, T unavailable)
    {
        if (!GetNumberOfPhysicalMonitorsFromHMONITOR(monitor.Handle, out uint count) || count != 1)
            return unavailable;
        var physical = new PhysicalMonitor[1];
        if (!GetPhysicalMonitorsFromHMONITOR(monitor.Handle, count, physical)) return unavailable;
        try { return action(physical[0].Handle); }
        finally { DestroyPhysicalMonitors(count, physical); }
    }

    private static int ReadDdc(nint handle)
    {
        if (GetMonitorBrightness(handle, out uint min, out uint current, out uint max) && max > min)
            return ToPercent(current, min, max);
        if (GetVCPFeatureAndVCPFeatureReply(handle, BrightnessCode, out _, out current, out max) && max > 0)
            return ToPercent(current, 0, max);
        if (GetVCPFeatureAndVCPFeatureReply(handle, BacklightCode, out _, out current, out max) && max > 0)
            return ToPercent(current, 0, max);
        return -1;
    }

    private static int ToPercent(uint value, uint min, uint max) =>
        (int)Math.Round((Math.Clamp(value, min, max) - min) * 100.0 / (max - min));

    private static bool WriteDdc(nint handle, int percent)
    {
        if (GetMonitorBrightness(handle, out uint min, out _, out uint max) && max > min)
        {
            uint value = min + (uint)Math.Round((max - min) * (percent / 100.0));
            if (SetMonitorBrightness(handle, value))
            {
                Thread.Sleep(60);
                if (GetMonitorBrightness(handle, out _, out uint applied, out _) && applied == value)
                    return true;
            }
        }
        return WriteVcp(handle, BrightnessCode, percent) || WriteVcp(handle, BacklightCode, percent);
    }

    private static bool WriteVcp(nint handle, byte code, int percent)
    {
        if (!GetVCPFeatureAndVCPFeatureReply(handle, code, out _, out _, out uint max) || max == 0)
            return false;
        uint value = (uint)Math.Round(max * (percent / 100.0));
        if (!SetVCPFeature(handle, code, value)) return false;
        // A monitor can acknowledge the command but ignore it in HDR.
        Thread.Sleep(60);
        return GetVCPFeatureAndVCPFeatureReply(handle, code, out _, out uint applied, out _) && applied == value;
    }

    private static int ReadWmi(string displayId)
    {
        using var monitor = FindWmiMonitor("WmiMonitorBrightness", displayId);
        return monitor is null ? -1 : Convert.ToInt32(monitor["CurrentBrightness"]);
    }

    private static bool WriteWmi(string displayId, int percent)
    {
        using var monitor = FindWmiMonitor("WmiMonitorBrightnessMethods", displayId);
        if (monitor is null) return false;
        using var args = monitor.GetMethodParameters("WmiSetBrightness");
        args["Timeout"] = 1u;
        args["Brightness"] = (byte)percent;
        using var result = monitor.InvokeMethod("WmiSetBrightness", args, null);
        return result?["ReturnValue"] is uint code && code == 0;
    }

    private static ManagementObject? FindWmiMonitor(string className, string displayId)
    {
        // DisplayConfig uses \\?\DISPLAY#model#instance#{interface-guid}; WMI reports
        // DISPLAY\model\instance_0. Compare the instance, including the connector.
        string[] parts = displayId.Split('#');
        if (parts.Length < 4 || !parts[0].Equals(@"\\?\DISPLAY", StringComparison.OrdinalIgnoreCase))
            return null;
        string instance = $@"DISPLAY\{parts[1]}\{parts[2]}";
        using var searcher = new ManagementObjectSearcher(@"root\wmi",
            $"SELECT * FROM {className} WHERE Active=True");
        using var matches = searcher.Get();
        foreach (ManagementObject candidate in matches)
        {
            string? name = candidate["InstanceName"] as string;
            if (string.Equals(name, instance, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, instance + "_0", StringComparison.OrdinalIgnoreCase))
                return candidate;
            candidate.Dispose();
        }
        return null;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PhysicalMonitor
    {
        public nint Handle;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
    }

    [DllImport("dxva2.dll")] private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(nint monitor, out uint count);
    [DllImport("dxva2.dll")] private static extern bool GetPhysicalMonitorsFromHMONITOR(nint monitor, uint count, [Out] PhysicalMonitor[] physical);
    [DllImport("dxva2.dll")] private static extern bool DestroyPhysicalMonitors(uint count, PhysicalMonitor[] physical);
    [DllImport("dxva2.dll")] private static extern bool GetMonitorBrightness(nint monitor, out uint min, out uint current, out uint max);
    [DllImport("dxva2.dll")] private static extern bool SetMonitorBrightness(nint monitor, uint value);
    [DllImport("dxva2.dll")] private static extern bool GetVCPFeatureAndVCPFeatureReply(nint monitor, byte code, out int type, out uint current, out uint max);
    [DllImport("dxva2.dll")] private static extern bool SetVCPFeature(nint monitor, byte code, uint value);
}
