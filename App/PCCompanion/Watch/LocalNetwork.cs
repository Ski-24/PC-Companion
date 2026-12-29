using System.Net;
using System.Net.Sockets;

namespace PCCompanion.Watch;

internal sealed record LocalNetwork(string Key, string Label, IPAddress Address, IPAddress Mask)
{
    public static bool Private(IPAddress ip) => ip.AddressFamily == AddressFamily.InterNetwork &&
        ip.GetAddressBytes() is [10, _, _, _] or [172, >= 16 and <= 31, _, _] or [192, 168, _, _];

    public bool Allows(IPAddress peer)
    {
        if (!Private(Address) || !Private(peer) || Mask.Equals(IPAddress.Any)) return false;
        var network = Address.GetAddressBytes();
        var remote = peer.GetAddressBytes();
        var mask = Mask.GetAddressBytes();
        for (int i = 0; i < 4; i++)
            if ((network[i] & mask[i]) != (remote[i] & mask[i])) return false;
        return true;
    }
}
