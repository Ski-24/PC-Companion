using System.Management;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace PCCompanion.Watch;

internal static class WindowsNetworks
{
    // Read all categories to distinguish a Public profile from a failed scan.
    // Neither case is allowed to start or keep a listener.
    public static NetworkScan Scan()
    {
        List<ConnectionProfile> profiles;
        try { profiles = Profiles(); }
        catch (Exception ex)
        {
            return new([], $"Windows could not read network profiles (0x{ex.HResult:X8}). Check Get-NetConnectionProfile in PowerShell and refresh.");
        }
        try { return NetworkScan.Match(profiles, Addresses()); }
        catch (Exception ex)
        {
            return new([], $"Windows could not read adapter addresses (0x{ex.HResult:X8}). Check your connection and refresh.");
        }
    }

    private static List<ConnectionProfile> Profiles()
    {
        var profiles = new List<ConnectionProfile>();
        using var query = new ManagementObjectSearcher(@"root\StandardCimv2", "SELECT * FROM MSFT_NetConnectionProfile");
        using var results = query.Get();
        foreach (ManagementBaseObject result in results)
        {
            using (result)
            {
                if (result["InterfaceIndex"] is not { } index) continue;
                int category = result["NetworkCategory"] is { } value ? Convert.ToInt32(value) : -1;
                profiles.Add(new(Convert.ToInt32(index), result["Name"] as string ?? "", category));
            }
        }
        return profiles;
    }

    private static IEnumerable<AdapterAddress> Addresses()
    {
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.OperationalStatus != OperationalStatus.Up || !NetworkScan.Supported(adapter.NetworkInterfaceType)
                || !adapter.Supports(NetworkInterfaceComponent.IPv4)) continue;
            var ip = adapter.GetIPProperties();
            if (ip.GetIPv4Properties() is not { } ipv4) continue;
            foreach (var address in ip.UnicastAddresses)
            {
                if (address.Address.AddressFamily == AddressFamily.InterNetwork)
                    yield return new(ipv4.Index, adapter.Id, adapter.Name, address.Address, address.IPv4Mask);
            }
        }
    }
}
