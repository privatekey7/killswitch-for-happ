using System.Net;

namespace HappKillSwitch.Tests;

public class FilterPlanTests
{
    private static readonly string[] Apps =
    [
        @"C:\Program Files\FlyFrogLLC\Happ\core\xray.exe",
        @"C:\Program Files\FlyFrogLLC\Happ\Happ.exe",
    ];

    private static IReadOnlyList<FilterSpec> Plan() => FilterPlan.Build(KillSwitchPolicy.Default(Apps));

    private static FilterSpec At(int index) => Plan().Single(f => f.Index == index);

    [Fact]
    public void Persistent_filters_have_fixed_order_weights_and_actions()
    {
        // Index, name, IP version, weight, action: the set checked on real machines. Change on purpose only.
        var expected = new (int, string, IpVersion, byte, FilterAction)[]
        {
            (0, "Happ programs v4", IpVersion.V4, 15, FilterAction.Permit),
            (1, "Happ programs v6", IpVersion.V6, 15, FilterAction.Permit),
            (2, "loopback v4", IpVersion.V4, 14, FilterAction.Permit),
            (3, "loopback v6", IpVersion.V6, 14, FilterAction.Permit),
            (4, "block DNS outside tunnel v4", IpVersion.V4, 13, FilterAction.Block),
            (5, "block DNS outside tunnel v6", IpVersion.V6, 13, FilterAction.Block),
            (6, "local network v4", IpVersion.V4, 12, FilterAction.Permit),
            (7, "local network v6", IpVersion.V6, 12, FilterAction.Permit),
            (8, "block outside tunnel v4", IpVersion.V4, 1, FilterAction.Block),
            (9, "block outside tunnel v6", IpVersion.V6, 1, FilterAction.Block),
        };

        var actual = Plan().Where(f => f.Lifetime == FilterLifetime.Persistent)
            .Select(f => (f.Index, f.Name, f.Version, f.Weight, f.Action)).ToArray();

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Happ_permit_lists_every_program()
    {
        var conditions = At(0).Conditions;

        Assert.Equal(Apps, conditions.OfType<AppCondition>().Select(c => c.Path));
        Assert.Equal(Apps.Length, conditions.Count);
    }

    [Fact]
    public void Dns_block_covers_53_and_853_only_outside_the_tunnel()
    {
        var conditions = At(4).Conditions;

        Assert.Equal(new ushort[] { 53, 853 }, conditions.OfType<RemotePortCondition>().Select(c => c.Port));
        Assert.Equal(KillSwitchPolicy.TunInterfaceType, Assert.Single(conditions.OfType<NotInterfaceTypeCondition>()).InterfaceType);
        Assert.Equal(3, conditions.Count);
    }

    [Fact]
    public void Local_network_permit_has_the_private_and_multicast_ranges()
    {
        string[] v4 = ["10.0.0.0/8", "169.254.0.0/16", "172.16.0.0/12", "192.168.0.0/16", "224.0.0.0/3"];
        string[] v6 = ["fe80::/10", "fc00::/7", "ff00::/8"];

        Assert.Equal(v4, Subnets(At(6)));
        Assert.Equal(v6, Subnets(At(7)));
        Assert.Equal(["127.0.0.0/8"], Subnets(At(2)));
        Assert.Equal(["::1/128"], Subnets(At(3)));
    }

    [Fact]
    public void Block_outside_tunnel_matches_every_non_tunnel_interface()
    {
        foreach (var index in new[] { 8, 9 })
        {
            var condition = Assert.Single(At(index).Conditions);
            Assert.Equal(KillSwitchPolicy.TunInterfaceType, Assert.IsType<NotInterfaceTypeCondition>(condition).InterfaceType);
        }
    }

    [Fact]
    public void Boot_time_twins_block_everything_but_loopback_before_the_filter_service_starts()
    {
        var boot = Plan().Where(f => f.Lifetime == FilterLifetime.BootTime)
            .Select(f => (f.Index, f.Name, f.Version, f.Weight, f.Action, f.Conditions.Count)).ToArray();

        var expected = new (int, string, IpVersion, byte, FilterAction, int)[]
        {
            (10, "boot: loopback v4", IpVersion.V4, 14, FilterAction.Permit, 1),
            (11, "boot: loopback v6", IpVersion.V6, 14, FilterAction.Permit, 1),
            (12, "boot: block all v4", IpVersion.V4, 1, FilterAction.Block, 0),
            (13, "boot: block all v6", IpVersion.V6, 1, FilterAction.Block, 0),
        };
        Assert.Equal(expected, boot);
        Assert.Equal(["127.0.0.0/8"], Subnets(At(10)));
        Assert.Equal(["::1/128"], Subnets(At(11)));
    }

    [Fact]
    public void Indices_fit_the_slots_disable_deletes()
    {
        // Disable deletes filter keys 0..15: every filter we add must be inside that range.
        var indices = Plan().Select(f => f.Index).ToArray();

        Assert.Equal(indices.Length, indices.Distinct().Count());
        Assert.All(indices, i => Assert.InRange(i, 0, WfpKeys.FilterSlots - 1));
    }

    [Fact]
    public void Weights_rank_happ_then_loopback_then_dns_block_then_lan_then_block_all()
    {
        byte[] weights = [At(0).Weight, At(2).Weight, At(4).Weight, At(6).Weight, At(8).Weight];

        Assert.Equal(weights.OrderDescending(), weights);
        Assert.Equal(weights.Length, weights.Distinct().Count());
    }

    [Fact]
    public void Runet_proxy_is_permitted_next_to_happ_when_installed()
    {
        const string runet = @"C:\Program Files\HappKillSwitch\runet\xray-runet.exe";
        var plan = FilterPlan.Build(KillSwitchPolicy.Default([.. Apps, runet]));

        Assert.Contains(plan.Single(f => f.Index == 0).Conditions, c => c is AppCondition a && a.Path == runet);
    }

    [Fact]
    public void Empty_program_list_is_refused()
    {
        // Without Happ in the permit list the kill switch would block the tunnel itself.
        Assert.Throws<ArgumentException>(() => KillSwitchPolicy.Default([]));
    }

    [Fact]
    public void Relative_program_path_is_refused()
    {
        Assert.Throws<ArgumentException>(() => KillSwitchPolicy.Default([@"core\xray.exe"]));
    }

    [Fact]
    public void Pause_permits_everything_until_reboot()
    {
        var pause = FilterPlan.Pause().Select(f => (f.Index, f.Name, f.Version, f.Lifetime, f.Weight, f.Action, f.Conditions.Count)).ToArray();

        var expected = new (int, string, IpVersion, FilterLifetime, byte, FilterAction, int)[]
        {
            (14, "paused: permit all v4", IpVersion.V4, FilterLifetime.UntilReboot, 15, FilterAction.Permit, 0),
            (15, "paused: permit all v6", IpVersion.V6, FilterLifetime.UntilReboot, 15, FilterAction.Permit, 0),
        };
        Assert.Equal(expected, pause);
    }

    [Fact]
    public void Pause_outranks_every_block_and_keeps_its_own_slots()
    {
        var plan = Plan();
        var pause = FilterPlan.Pause();

        Assert.All(pause, p => Assert.True(p.Weight > plan.Where(f => f.Action == FilterAction.Block).Max(f => f.Weight)));
        Assert.Empty(pause.Select(p => p.Index).Intersect(plan.Select(f => f.Index)));
        Assert.All(pause, p => Assert.InRange(p.Index, 0, WfpKeys.FilterSlots - 1));
    }

    private static string[] Subnets(FilterSpec filter) =>
        filter.Conditions.OfType<RemoteSubnetCondition>().Select(c => c.Network.ToString()).ToArray();
}
