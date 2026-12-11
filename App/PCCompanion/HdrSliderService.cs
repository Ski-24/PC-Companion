using System.Runtime.InteropServices;

namespace PCCompanion;

/// <summary>
/// Controls the "SDR content brightness" slider in HDR mode via undocumented dwmapi.dll ordinal 171.
/// Value range 1.0–6.0 matches the Windows Settings slider.
/// </summary>
static class HdrSliderService
{
    private delegate void SdrBoostFn(IntPtr hmonitor, double value);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    static extern IntPtr LoadLibrary(string path);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr GetProcAddress(IntPtr hModule, uint ordinal);

    private static readonly Lazy<SdrBoostFn?> Boost = new(() =>
    {
        try
        {
            var library = LoadLibrary("dwmapi.dll");
            if (library == IntPtr.Zero) return null;
            var address = GetProcAddress(library, 171);
            return address == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer<SdrBoostFn>(address);
        }
        catch { return null; }
    });

    public static bool IsSupported => Boost.Value is not null;

    /// <summary>Sets SDR content brightness for a specific HDR display.</summary>
    public static bool Set(string displayId, double value)
    {
        if (Boost.Value is not { } setBoost) return false;
        try
        {
            var monitor = HdrDetector.Find(displayId);
            if (monitor is null || !HdrDetector.IsEnabled(monitor)) return false;
            setBoost(monitor.Handle, value);
            return true;
        }
        catch { return false; }
    }

}
