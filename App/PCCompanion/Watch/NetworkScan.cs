using System.Net;
using System.Net.NetworkInformation;

namespace PCCompanion.Watch;

internal sealed record ConnectionProfile(int Index, string Name, int Category);
internal sealed record AdapterAddress(int Index, string Id, string Name, IPAddress Address, IPAddress Mask);

// Match by interface index only. An RFC 1918 address does not establish trust.
internal sealed record NetworkScan(List<LocalNetwork> Choices, string? Problem)
{
    public static bool Supported(NetworkInterfaceType type) => type is
        NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or
        NetworkInterfaceType.FastEthernetT or NetworkInterfaceType.FastEthernetFx or
        NetworkInterfaceType.Wireless80211;

    public static NetworkScan Match(IReadOnlyList<ConnectionProfile> profiles, IEnumerable<AdapterAddress> addresses)
    {
        var choices = new List<LocalNetwork>();
        bool publicConnection = false, privateConnection = false;
        foreach (var adapter in addresses)
        {
            if (adapter.Index <= 0) continue;
            var matches = profiles.Where(p => p.Index == adapter.Index).ToArray();
            // A mixed or unidentified profile cannot authorize this adapter.
            if (matches.Length != 1) continue;
            var profile = matches[0];
            if (profile.Category == 0) publicConnection = true;
            if (profile.Category != 1 || string.IsNullOrWhiteSpace(profile.Name)) continue;
            privateConnection = true;
            if (!LocalNetwork.Private(adapter.Address) || adapter.Mask.Equals(IPAddress.Any)) continue;
            var key = $"{adapter.Id}|{profile.Name}";
            if (choices.Any(c => c.Key == key)) continue;
            choices.Add(new(key, $"{adapter.Name} · {profile.Name} · {adapter.Address}",
                adapter.Address, adapter.Mask));
        }

        if (choices.Count > 0) return new(choices, null);
        if (privateConnection) return new([], "A Private connection has no usable home IPv4 address. Check the adapter’s IPv4 settings, then refresh.");
        if (publicConnection) return new([], "Windows marks this connection Public. Only on trusted home Wi-Fi or Ethernet, choose Private in Windows Settings → Network & internet, then refresh.");
        return new([], "No verified Private connection. Connect to home Wi-Fi or Ethernet with IPv4 and refresh networks.");
    }
}
