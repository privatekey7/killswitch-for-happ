using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace HappKillSwitch;

/// <summary>The network past the tunnel: what a leak would use.</summary>
public static class PhysicalNetwork
{
    /// <summary>Connected adapters other than the Happ TUN adapter and loopback.</summary>
    public static IReadOnlyList<NetworkInterface> Adapters() =>
        [.. NetworkInterface.GetAllNetworkInterfaces().Where(n =>
            n.OperationalStatus == OperationalStatus.Up &&
            n.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
            !IsTunnel(n))];

    /// <summary>True when the Happ TUN adapter is up.</summary>
    public static bool TunnelUp() =>
        NetworkInterface.GetAllNetworkInterfaces().Any(n => IsTunnel(n) && n.OperationalStatus == OperationalStatus.Up);

    /// <summary>
    /// Every address a socket can bind to past the tunnel: IPv4 of each physical adapter and its
    /// global IPv6 (a second adapter or IPv6 must not become a hole). Only adapters with a gateway
    /// of that family can reach the internet; internal ones (Hyper-V switches of WSL) cannot.
    /// </summary>
    public static IReadOnlyList<IPAddress> BypassAddresses() =>
        [.. Adapters().SelectMany(n =>
        {
            var p = n.GetIPProperties();
            bool gw4 = p.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));
            bool gw6 = p.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetworkV6 && !g.Address.Equals(IPAddress.IPv6Any));
            return p.UnicastAddresses.Select(u => u.Address).Where(a =>
                gw4 && a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a) && !IsLinkLocalV4(a) ||
                gw6 && a.AddressFamily == AddressFamily.InterNetworkV6 && !a.IsIPv6LinkLocal && !a.IsIPv6SiteLocal &&
                !a.IsIPv6UniqueLocal && !IPAddress.IsLoopback(a));
        })];

    /// <summary>
    /// DNS servers in the local network Windows may ask past the tunnel: the router and private
    /// DNS servers of physical adapters. Same as Get-LanDnsServer in PhysicalPath.psm1.
    /// </summary>
    public static IReadOnlyList<IPAddress> LanDnsServers()
    {
        var servers = Adapters().SelectMany(n =>
        {
            var p = n.GetIPProperties();
            return p.DnsAddresses.Concat(p.GatewayAddresses.Select(g => g.Address));
        });
        return [.. servers.Where(a => a.AddressFamily == AddressFamily.InterNetwork && IsPrivateV4(a)).Distinct()];
    }

    internal static bool IsTunnel(NetworkInterface n) => (uint)n.NetworkInterfaceType == KillSwitchPolicy.TunInterfaceType;

    internal static bool IsPrivateV4(IPAddress a)
    {
        byte[] b = a.GetAddressBytes();
        return b[0] == 10 || (b[0] == 192 && b[1] == 168) || (b[0] == 172 && b[1] is >= 16 and <= 31) || IsLinkLocalV4(a);
    }

    private static bool IsLinkLocalV4(IPAddress a)
    {
        byte[] b = a.GetAddressBytes();
        return b[0] == 169 && b[1] == 254;
    }
}
