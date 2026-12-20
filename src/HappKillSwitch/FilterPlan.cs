using System.Net;

namespace HappKillSwitch;

public enum IpVersion { V4, V6 }

public enum FilterAction { Permit, Block }

/// <summary>
/// Persistent filters are restored by the Base Filtering Engine when it starts. Boot-time filters
/// are enforced by tcpip.sys from the start of the boot until then, so there is no unprotected window.
/// WFP refuses both flags on one filter, so the boot window gets its own twin filters.
/// UntilReboot filters have neither flag: they live until the filter service stops, so a pause
/// can never outlive a reboot.
/// </summary>
public enum FilterLifetime { Persistent, BootTime, UntilReboot }

/// <summary>WFP filter condition. Conditions on the same field are OR-ed, on different fields AND-ed.</summary>
public abstract record FilterCondition;

public sealed record AppCondition(string Path) : FilterCondition;

public sealed record RemoteSubnetCondition(IPNetwork Network) : FilterCondition;

public sealed record RemotePortCondition(ushort Port) : FilterCondition;

public sealed record NotInterfaceTypeCondition(uint InterfaceType) : FilterCondition;

public sealed record FilterSpec(
    int Index,
    string Name,
    IpVersion Version,
    FilterLifetime Lifetime,
    byte Weight,
    FilterAction Action,
    IReadOnlyList<FilterCondition> Conditions);

/// <summary>What the kill switch allows outside the tunnel.</summary>
public sealed record KillSwitchPolicy(
    IReadOnlyList<string> Apps,
    IReadOnlyList<IPNetwork> LoopbackV4,
    IReadOnlyList<IPNetwork> LoopbackV6,
    IReadOnlyList<IPNetwork> LanV4,
    IReadOnlyList<IPNetwork> LanV6,
    IReadOnlyList<ushort> DnsPorts)
{
    /// <summary>IF_TYPE_PROP_VIRTUAL: the Wintun adapter "happ-xray" that Happ creates in TUN mode.</summary>
    public const uint TunInterfaceType = 53;

    public static KillSwitchPolicy Default(IReadOnlyList<string> apps)
    {
        ArgumentNullException.ThrowIfNull(apps);
        if (apps.Count == 0)
        {
            throw new ArgumentException("No programs to permit: the kill switch would block Happ itself.", nameof(apps));
        }

        var relative = apps.FirstOrDefault(a => !Path.IsPathFullyQualified(a));
        if (relative is not null)
        {
            throw new ArgumentException($"Program path must be absolute: '{relative}'.", nameof(apps));
        }

        return new KillSwitchPolicy(
            apps,
            Nets("127.0.0.0/8"),
            Nets("::1/128"),
            Nets("10.0.0.0/8", "169.254.0.0/16", "172.16.0.0/12", "192.168.0.0/16", "224.0.0.0/3"),
            Nets("fe80::/10", "fc00::/7", "ff00::/8"),
            [53, 853]);   // plain DNS and DNS over TLS
    }

    private static IPNetwork[] Nets(params string[] cidrs) => [.. cidrs.Select(c => IPNetwork.Parse(c))];
}

public static class FilterPlan
{
    /// <summary>
    /// Filters in one sublayer; the highest weight that matches decides.
    /// Persistent filters for the running system, plus boot-time twins for the start of the boot.
    /// </summary>
    public static IReadOnlyList<FilterSpec> Build(KillSwitchPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);

        FilterCondition notTun = new NotInterfaceTypeCondition(KillSwitchPolicy.TunInterfaceType);
        FilterCondition[] apps = [.. policy.Apps.Select(a => new AppCondition(a))];
        // (port 53 OR port 853) AND not TUN.
        FilterCondition[] dns = [.. policy.DnsPorts.Select(p => new RemotePortCondition(p)), notTun];

        var plan = new List<FilterSpec>();
        void Add(string name, IpVersion v, FilterLifetime life, byte weight, FilterAction action, IEnumerable<FilterCondition> conds) =>
            plan.Add(new FilterSpec(plan.Count, name, v, life, weight, action, [.. conds]));

        const FilterLifetime p = FilterLifetime.Persistent;
        Add("Happ programs v4", IpVersion.V4, p, 15, FilterAction.Permit, apps);
        Add("Happ programs v6", IpVersion.V6, p, 15, FilterAction.Permit, apps);
        Add("loopback v4", IpVersion.V4, p, 14, FilterAction.Permit, Subnets(policy.LoopbackV4));
        Add("loopback v6", IpVersion.V6, p, 14, FilterAction.Permit, Subnets(policy.LoopbackV6));
        // Higher weight wins inside the sublayer: DNS block must outrank the LAN permit.
        Add("block DNS outside tunnel v4", IpVersion.V4, p, 13, FilterAction.Block, dns);
        Add("block DNS outside tunnel v6", IpVersion.V6, p, 13, FilterAction.Block, dns);
        Add("local network v4", IpVersion.V4, p, 12, FilterAction.Permit, Subnets(policy.LanV4));
        Add("local network v6", IpVersion.V6, p, 12, FilterAction.Permit, Subnets(policy.LanV6));
        Add("block outside tunnel v4", IpVersion.V4, p, 1, FilterAction.Block, [notTun]);
        Add("block outside tunnel v6", IpVersion.V6, p, 1, FilterAction.Block, [notTun]);

        // Before the filter service starts no program of ours runs: only loopback stays open.
        const FilterLifetime b = FilterLifetime.BootTime;
        Add("boot: loopback v4", IpVersion.V4, b, 14, FilterAction.Permit, Subnets(policy.LoopbackV4));
        Add("boot: loopback v6", IpVersion.V6, b, 14, FilterAction.Permit, Subnets(policy.LoopbackV6));
        Add("boot: block all v4", IpVersion.V4, b, 1, FilterAction.Block, []);
        Add("boot: block all v6", IpVersion.V6, b, 1, FilterAction.Block, []);

        return plan;
    }

    /// <summary>
    /// Pause: permit everything above every block, in slots the plan does not use. The kill switch
    /// filters stay in place, so after a reboot protection holds from the first moment, without
    /// waiting for any task. Enable removes the pause together with everything else.
    /// </summary>
    public static IReadOnlyList<FilterSpec> Pause() =>
    [
        new(14, "paused: permit all v4", IpVersion.V4, FilterLifetime.UntilReboot, 15, FilterAction.Permit, []),
        new(15, "paused: permit all v6", IpVersion.V6, FilterLifetime.UntilReboot, 15, FilterAction.Permit, []),
    ];

    private static IEnumerable<FilterCondition> Subnets(IEnumerable<IPNetwork> nets) =>
        nets.Select(n => new RemoteSubnetCondition(n));
}
