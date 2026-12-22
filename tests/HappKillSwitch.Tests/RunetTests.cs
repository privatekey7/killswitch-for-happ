using System.Text.Json;

namespace HappKillSwitch.Tests;

public class RunetTests
{
    private static readonly PhysicalAdapter Cable = new("Ethernet", true, false, 1_000_000_000);
    private static readonly PhysicalAdapter WiFi = new("Беспроводная сеть", true, true, 2_400_000_000);
    private static readonly PhysicalAdapter HyperV = new("vEthernet (Default Switch)", false, false, 10_000_000_000);

    [Fact]
    public void Cable_wins_over_a_faster_wifi() => Assert.Equal("Ethernet", RunetConfig.Choose([WiFi, HyperV, Cable]));

    [Fact]
    public void Wifi_takes_over_when_the_cable_is_pulled() => Assert.Equal(WiFi.Name, RunetConfig.Choose([HyperV, WiFi]));

    [Fact]
    public void Adapters_without_a_gateway_are_no_network() => Assert.Null(RunetConfig.Choose([HyperV]));

    [Fact]
    public void Config_listens_on_loopback_and_binds_to_the_adapter()
    {
        using var doc = JsonDocument.Parse(RunetConfig.Json(WiFi.Name, 10818));
        var inbound = Assert.Single(doc.RootElement.GetProperty("inbounds").EnumerateArray());
        Assert.Equal("127.0.0.1", inbound.GetProperty("listen").GetString());
        Assert.Equal(10818, inbound.GetProperty("port").GetInt32());
        Assert.False(inbound.GetProperty("settings").GetProperty("udp").GetBoolean());

        var outbound = Assert.Single(doc.RootElement.GetProperty("outbounds").EnumerateArray());
        Assert.Equal("freedom", outbound.GetProperty("protocol").GetString());
        var sockopt = outbound.GetProperty("streamSettings").GetProperty("sockopt");
        Assert.Equal(WiFi.Name, sockopt.GetProperty("interface").GetString());
        Assert.Equal("UseIPv4", sockopt.GetProperty("domainStrategy").GetString());
    }

    /// <summary>The kill switch blocks port 53 outside the tunnel, and https+local would skip the bound outbound.</summary>
    [Fact]
    public void Config_asks_dns_over_https_through_the_bound_outbound()
    {
        using var doc = JsonDocument.Parse(RunetConfig.Json("Ethernet", 10818));
        var dns = doc.RootElement.GetProperty("dns");
        Assert.Equal("https://common.dot.dns.yandex.net/dns-query", Assert.Single(dns.GetProperty("servers").EnumerateArray()).GetString());
        Assert.Equal(2, dns.GetProperty("hosts").GetProperty("common.dot.dns.yandex.net").GetArrayLength());
    }

    [Fact]
    public void Window_uses_the_browser_that_already_has_the_profile()
    {
        Browser chrome = new("chrome", "c"), edge = new("edge", "e");
        Assert.Equal(chrome, RunetWindow.Choose([chrome, edge], _ => false));
        Assert.Equal(edge, RunetWindow.Choose([chrome, edge], id => id == "edge"));
        Assert.Equal(edge, RunetWindow.Choose([edge], _ => false));
        Assert.Null(RunetWindow.Choose([], _ => true));
    }

    [Fact]
    public void Window_has_its_own_profile_a_fixed_proxy_and_closed_webrtc()
    {
        var args = RunetWindow.Arguments(@"C:\p", 10818);
        Assert.Contains(@"--user-data-dir=C:\p", args);
        Assert.Contains("--proxy-server=socks5://127.0.0.1:10818", args);
        Assert.Contains("--webrtc-ip-handling-policy=disable_non_proxied_udp", args);
    }
}
