using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace MyFreeBikeControlApp.Obc;

/// <summary>Helpers for finding the local machine's LAN IPv4 address(es) for mDNS A records.</summary>
public static class NetworkUtils
{
    /// <summary>
    /// Returns the best-guess primary LAN IPv4 address: the first up, non-loopback,
    /// non-virtual interface with a routable IPv4. Falls back to loopback if nothing
    /// suitable is found (so the responder still functions on a single machine).
    /// </summary>
    public static IPAddress GetPrimaryIPv4()
    {
        var candidates = GetAllIPv4().ToList();
        return candidates.Count > 0 ? candidates[0] : IPAddress.Loopback;
    }

    /// <summary>All operational, non-loopback IPv4 addresses, preferring Ethernet/Wi-Fi.</summary>
    public static IEnumerable<IPAddress> GetAllIPv4()
    {
        var result = new List<(int rank, IPAddress addr)>();

        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            if (nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;

            // Deprioritize virtual adapters (VMware/Hyper-V/VirtualBox) which often
            // report Up but aren't on the physical LAN MyWhoosh runs on.
            string desc = nic.Description.ToLowerInvariant();
            bool virtualish = desc.Contains("virtual") || desc.Contains("vmware")
                || desc.Contains("hyper-v") || desc.Contains("loopback");

            int typeRank = nic.NetworkInterfaceType switch
            {
                NetworkInterfaceType.Ethernet => 0,
                NetworkInterfaceType.Wireless80211 => 1,
                _ => 2,
            };

            foreach (var ua in nic.GetIPProperties().UnicastAddresses)
            {
                if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                if (IPAddress.IsLoopback(ua.Address)) continue;
                if (ua.Address.ToString().StartsWith("169.254")) continue; // APIPA / link-local

                int rank = (virtualish ? 10 : 0) + typeRank;
                result.Add((rank, ua.Address));
            }
        }

        return result.OrderBy(r => r.rank).Select(r => r.addr);
    }
}
