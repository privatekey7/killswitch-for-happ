namespace HappKillSwitch.Tests;

public class TrayStatusTests
{
    private static readonly RunetInfo NoRunet = new(RunetState.NotInstalled);

    private static TraySnapshot Snap(Protection p, bool tunnel, ExitInfo? exit = null, RunetInfo? runet = null) =>
        new(p, tunnel, exit, runet ?? NoRunet);

    [Theory]
    [InlineData(Protection.On, true, TrayLevel.Green)]
    [InlineData(Protection.On, false, TrayLevel.Yellow)]
    [InlineData(Protection.Off, true, TrayLevel.Red)]
    [InlineData(Protection.Off, false, TrayLevel.Red)]
    [InlineData(Protection.Unknown, true, TrayLevel.Gray)]
    [InlineData(Protection.Unknown, false, TrayLevel.Gray)]
    public void Level_follows_protection_first_then_tunnel(Protection p, bool tunnel, TrayLevel expected)
    {
        Assert.Equal(expected, Snap(p, tunnel).Level);
    }

    [Theory]
    [InlineData(new[] { ProbeOutcome.Blocked }, Protection.On)]
    [InlineData(new[] { ProbeOutcome.Blocked, ProbeOutcome.Blocked }, Protection.On)]
    [InlineData(new[] { ProbeOutcome.Blocked, ProbeOutcome.Connected }, Protection.Off)]   // second adapter or IPv6 hole
    [InlineData(new[] { ProbeOutcome.Connected, ProbeOutcome.TimedOut }, Protection.Off)]
    [InlineData(new[] { ProbeOutcome.Blocked, ProbeOutcome.TimedOut }, Protection.Unknown)]
    [InlineData(new[] { ProbeOutcome.Failed }, Protection.Unknown)]
    [InlineData(new ProbeOutcome[0], Protection.Unknown)]   // no physical network
    public void Probe_outcomes_fold_into_protection(ProbeOutcome[] outcomes, Protection expected)
    {
        Assert.Equal(expected, StatusChecks.Fold(outcomes));
    }

    [Fact]
    public void First_snapshot_sets_the_baseline_without_events()
    {
        var d = new TrayEventDetector();

        Assert.Empty(d.Next(Snap(Protection.Off, false)));
    }

    [Fact]
    public void One_failed_tunnel_check_is_not_a_drop_two_are()
    {
        var d = new TrayEventDetector();
        d.Next(Snap(Protection.On, true));

        Assert.Empty(d.Next(Snap(Protection.On, false)));
        var down = Assert.Single(d.Next(Snap(Protection.On, false)));
        Assert.Equal(new TrayEvent(TrayEventKind.VpnDown, Protected: true), down);
        Assert.Empty(d.Next(Snap(Protection.On, false)));   // reported once
        Assert.Equal(TrayEventKind.VpnBack, Assert.Single(d.Next(Snap(Protection.On, true))).Kind);
    }

    [Fact]
    public void A_blip_between_failures_resets_the_count()
    {
        var d = new TrayEventDetector();
        d.Next(Snap(Protection.On, true));

        Assert.Empty(d.Next(Snap(Protection.On, false)));
        Assert.Empty(d.Next(Snap(Protection.On, true)));
        Assert.Empty(d.Next(Snap(Protection.On, false)));
    }

    [Fact]
    public void Vpn_drop_without_kill_switch_says_traffic_goes_direct()
    {
        var d = new TrayEventDetector();
        d.Next(Snap(Protection.Off, true));
        d.Next(Snap(Protection.Off, false));

        Assert.Equal(new TrayEvent(TrayEventKind.VpnDown, Protected: false), Assert.Single(d.Next(Snap(Protection.Off, false))));
    }

    [Fact]
    public void Started_without_tunnel_reports_when_it_comes_up()
    {
        var d = new TrayEventDetector();
        d.Next(Snap(Protection.On, false));

        Assert.Equal(TrayEventKind.VpnBack, Assert.Single(d.Next(Snap(Protection.On, true))).Kind);
    }

    [Fact]
    public void Protection_lost_without_a_pause_is_a_leak()
    {
        var d = new TrayEventDetector();
        d.Next(Snap(Protection.On, true));

        Assert.Equal(TrayEventKind.Leak, Assert.Single(d.Next(Snap(Protection.Off, true))).Kind);
        Assert.Empty(d.Next(Snap(Protection.Off, true)));   // once per change
    }

    [Fact]
    public void A_network_blip_between_on_and_off_is_still_a_leak()
    {
        var d = new TrayEventDetector();
        d.Next(Snap(Protection.On, true));
        d.Next(Snap(Protection.Unknown, true));

        Assert.Equal(TrayEventKind.Leak, Assert.Single(d.Next(Snap(Protection.Off, true))).Kind);
    }

    [Fact]
    public void A_pause_from_the_tray_is_not_a_leak_but_only_once()
    {
        var d = new TrayEventDetector();
        d.Next(Snap(Protection.On, true));
        d.MarkPausedByUser();

        Assert.Empty(d.Next(Snap(Protection.Off, true)));
        d.Next(Snap(Protection.On, true));   // enabled again: the pause is used up
        Assert.Equal(TrayEventKind.Leak, Assert.Single(d.Next(Snap(Protection.Off, true))).Kind);
    }

    /// <summary>The tray keeps measuring while the UAC prompt waits: "on" then does not use the pause up.</summary>
    [Fact]
    public void A_refresh_during_the_uac_prompt_does_not_turn_the_pause_into_a_leak()
    {
        var d = new TrayEventDetector();
        d.Next(Snap(Protection.On, true));
        d.MarkPausedByUser();

        Assert.Empty(d.Next(Snap(Protection.On, true)));
        Assert.Empty(d.Next(Snap(Protection.Unknown, false)));
        Assert.Empty(d.Next(Snap(Protection.On, true)));
        Assert.Empty(d.Next(Snap(Protection.Off, true)));
    }

    [Fact]
    public void A_declined_pause_does_not_hide_a_later_leak()
    {
        var d = new TrayEventDetector();
        d.Next(Snap(Protection.On, true));
        d.MarkPausedByUser();
        d.CancelPause();   // UAC said No

        Assert.Equal(TrayEventKind.Leak, Assert.Single(d.Next(Snap(Protection.Off, true))).Kind);
    }

    [Fact]
    public void Started_with_protection_off_is_not_a_leak_event()
    {
        var d = new TrayEventDetector();
        d.Next(Snap(Protection.Off, true));

        Assert.Empty(d.Next(Snap(Protection.Off, true)));
    }

    [Fact]
    public void Tooltip_shows_state_exit_and_runet_and_fits_the_notify_icon_limit()
    {
        var s = Snap(Protection.On, true, new ExitInfo("203.0.113.10", "DE"),
            new RunetInfo(RunetState.Works, new ExitInfo("192.0.2.100", "RU")));

        Assert.Equal("VPN и защита работают\nВыход: 203.0.113.10 DE\nОкно в Рунет: работает, 192.0.2.100", TrayText.Tooltip(s));

        var longest = Snap(Protection.On, true, new ExitInfo("2001:db8:ffff:ffff:ffff:ffff:ffff:ffff", "DE"),
            new RunetInfo(RunetState.Works, new ExitInfo("2001:db8:ffff:ffff:ffff:ffff:ffff:fffe", "RU")));
        Assert.True(TrayText.Tooltip(longest).Length <= TrayText.MaxTooltip);
    }

    [Fact]
    public void Tooltip_leaves_out_what_is_not_known()
    {
        Assert.Equal("VPN не подключён. Интернета нет, утечки нет", TrayText.Tooltip(Snap(Protection.On, false)));
        Assert.Equal("Kill Switch выключен, VPN нет\nОкно в Рунет: не отвечает",
            TrayText.Tooltip(Snap(Protection.Off, false, runet: new RunetInfo(RunetState.NoAnswer))));
    }

    [Fact]
    public void Cloudflare_trace_gives_ip_and_country()
    {
        const string trace = "fl=123\nh=1.1.1.1\nip=203.0.113.10\nts=1.2\nloc=DE\ntls=TLSv1.3\n";

        Assert.Equal(new ExitInfo("203.0.113.10", "DE"), CloudflareTrace.Parse(trace));
        Assert.Equal(new ExitInfo("2a01::1", "RU"), CloudflareTrace.Parse("ip=2a01::1\r\nloc=RU\r\n"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("<html>blocked</html>")]
    [InlineData("ip=not-an-ip\nloc=DE")]
    [InlineData("ip=1.2.3.4\nloc=xx")]
    [InlineData("ip=1.2.3.4")]
    public void Cloudflare_trace_rejects_anything_else(string? text)
    {
        Assert.Null(CloudflareTrace.Parse(text));
    }

    [Fact]
    public async Task RunetExitComesFromTheFirstAddressThatAnswers()
    {
        var hangs = new TaskCompletionSource<string?>();
        Task<string?>[] traces = [hangs.Task, Task.FromResult<string?>(null), Task.FromResult<string?>("ip=192.0.2.100\nloc=RU\n")];

        var exit = await StatusChecks.FirstExitAsync(traces).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(new ExitInfo("192.0.2.100", "RU"), exit);
        Assert.Null(await StatusChecks.FirstExitAsync([Task.FromResult<string?>(null), Task.FromResult<string?>("<html>")]));
    }

    [Theory]
    [InlineData("RU", false, RunetState.Works)]
    [InlineData("DE", true, RunetState.NotRussia)]
    [InlineData(null, true, RunetState.Works)] // Trace addresses blocked, Russian sites open.
    [InlineData(null, false, RunetState.NoAnswer)]
    public void RunetIsJudgedByExitThenByARussianSite(string? country, bool siteAnswers, RunetState expected) =>
        Assert.Equal(expected, StatusChecks.JudgeRunet(country is null ? null : new ExitInfo("192.0.2.100", country), siteAnswers).State);

    /// <summary>The tray shows the Runet line and its menu item only when there is a text.</summary>
    [Theory]
    [InlineData(RunetState.NotInstalled, false)]
    [InlineData(RunetState.Unchecked, false)]
    [InlineData(RunetState.Works, true)]
    [InlineData(RunetState.NotRussia, true)]
    [InlineData(RunetState.NoAnswer, true)]
    public void RunetIsMentionedOnlyWhenInstalled(RunetState state, bool shown) =>
        Assert.Equal(shown, TrayText.RunetLine(new RunetInfo(state)) is not null);
}

public class NotifyIconPathTests
{
    private static readonly Guid ProgramFilesX64 = new("6D809377-6AF0-444B-8957-A3773F02200E");
    private const string Self = @"C:\Program Files\HappKillSwitch\killswitch\KillSwitchTray.exe";

    private static string? Resolve(Guid g) => g == ProgramFilesX64 ? @"C:\Program Files" : null;

    [Fact]
    public void Known_folder_prefix_is_expanded_as_explorer_stores_it()
    {
        Assert.True(NotifyIconPath.Matches(@"{6D809377-6AF0-444B-8957-A3773F02200E}\HappKillSwitch\killswitch\KillSwitchTray.exe", Self, Resolve));
    }

    [Fact]
    public void Plain_path_matches_ignoring_case()
    {
        Assert.True(NotifyIconPath.Matches(@"c:\program files\happkillswitch\killswitch\killswitchtray.exe", Self, Resolve));
    }

    [Theory]
    [InlineData(@"{6D809377-6AF0-444B-8957-A3773F02200E}\HappKillSwitch\killswitch\ks.exe")]
    [InlineData(@"{905E63B6-C1BF-494E-B29C-65B732D3D21A}\HappKillSwitch\killswitch\KillSwitchTray.exe")]   // unknown folder
    [InlineData(@"C:\src\killswitch-for-happ\src\KillSwitchTray\bin\Release\net10.0-windows\KillSwitchTray.exe")]
    public void Other_programs_and_copies_do_not_match(string stored)
    {
        Assert.False(NotifyIconPath.Matches(stored, Self, Resolve));
    }
}
