using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Principal;

namespace HappKillSwitch;

/// <summary>Enable, disable, status and checks. Output goes to <paramref name="log"/>.</summary>
public sealed class KillSwitch(TextWriter log)
{
    /// <summary>Cloudflare DNS: an internet address that is never in the local network.</summary>
    public static readonly IPEndPoint InternetV4 = new(IPAddress.Parse("1.1.1.1"), 443);

    public static readonly IPEndPoint InternetV6 = new(IPAddress.Parse("2606:4700:4700::1111"), 443);

    private static readonly Uri TunnelCheckUri = new("https://www.gstatic.com/generate_204");
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(5);

    public static bool IsAdmin()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    public static IReadOnlyList<FilterSpec> CurrentPlan() => FilterPlan.Build(KillSwitchPolicy.Default(Programs.Permitted()));

    public void PrintPlan()
    {
        var plan = CurrentPlan();
        log.WriteLine("Permitted programs:");
        foreach (var app in plan[0].Conditions.OfType<AppCondition>())
        {
            log.WriteLine($"  {app.Path}");
        }

        log.WriteLine("Filters (highest weight that matches decides):");
        foreach (var f in plan)
        {
            log.WriteLine($"  {f.Index,2} {f.Lifetime,-10} w{f.Weight,-3} {f.Action,-6} {f.Name} ({Describe(f)})");
        }
    }

    /// <summary>
    /// Installs the filters in one transaction (the old ones stay until the new ones are in), then
    /// checks the result. With <paramref name="boot"/>: does not need the tunnel, waits for it before
    /// checking, and never removes the filters on a failed check (fail-closed).
    /// </summary>
    /// <returns>0 all checks passed, 1 a check could not prove protection, 2 a leak or failure.</returns>
    public async Task<int> EnableAsync(bool boot)
    {
        RequireAdmin();
        var before = Wfp.Read(WfpKeys.Production);
        bool wasOn = before is { Count: > 0 };
        log.WriteLine($"Before: {DescribeState(before)}");
        IReadOnlyList<FilterSpec> plan;
        try
        {
            plan = CurrentPlan();
        }
        catch (DirectoryNotFoundException e)
        {
            // Happ is gone: keep whatever filters are there rather than drop them.
            log.WriteLine($"{e.Message} Filters left as they are.");
            return 2;
        }

        if (!boot && !PhysicalNetwork.TunnelUp())
        {
            log.WriteLine("Happ tunnel is not up: connect Happ in TUN mode first, then enable.");
            return 2;
        }

        // Which LAN DNS servers answer now: after enabling each must go silent. Not at boot:
        // the query itself would leave past the tunnel before the filters are in.
        var answering = new List<IPAddress>();
        if (!wasOn && !boot)
        {
            foreach (var s in PhysicalNetwork.LanDnsServers())
            {
                if (await Probe.DnsAnswersAsync(s, ProbeTimeout).ConfigureAwait(false))
                {
                    answering.Add(s);
                }
            }
        }

        Wfp.Install(WfpKeys.Production, plan);
        log.WriteLine($"Kill switch filters installed: {plan.Count} ({(wasOn ? "replaced in place" : "was off")}).");

        if (boot && !await WaitForTunnelAsync(TimeSpan.FromMinutes(5)).ConfigureAwait(false))
        {
            log.WriteLine("Tunnel did not come up in 5 minutes. Filters stay: no internet until Happ connects.");
            return 1;
        }

        if (!await TunnelWorksAsync().ConfigureAwait(false))
        {
            if (!boot && !wasOn)
            {
                // First enable by hand with a broken tunnel: back to the state before.
                Wfp.Remove(WfpKeys.Production);
                log.WriteLine("Self-test failed: no internet through the tunnel with filters on. Filters removed, nothing changed.");
                return 2;
            }

            log.WriteLine("Self-test: no internet through the tunnel. Filters stay (fail-closed).");
            return 2;
        }

        log.WriteLine("Self-test: tunnel works.");
        int result = await CheckBypassAsync().ConfigureAwait(false);
        foreach (var s in answering)
        {
            if (await Probe.DnsAnswersAsync(s, ProbeTimeout).ConfigureAwait(false))
            {
                log.WriteLine($"LEAK: DNS server {s} still answers outside the tunnel.");
                result = 2;
            }
            else
            {
                log.WriteLine($"Self-test: DNS to {s} outside the tunnel is blocked.");
            }
        }

        log.WriteLine(result == 0 ? "Kill switch is ON. Without Happ there is no internet." : "Kill switch is installed, but see the messages above.");
        return result;
    }

    /// <summary>
    /// Pauses the kill switch until the next reboot or enable: a permit-all filter above the blocks.
    /// The block filters stay, so a reboot brings protection back from the first moment.
    /// </summary>
    /// <returns>0 paused, 2 there was nothing to pause.</returns>
    public int Disable()
    {
        RequireAdmin();
        var installed = Wfp.Read(WfpKeys.Production);
        if (installed is null || installed.Count == 0)
        {
            log.WriteLine("Kill switch is not installed: nothing to pause.");
            return 2;
        }

        if (!IsPaused(installed))
        {
            Wfp.AddFilters(WfpKeys.Production, FilterPlan.Pause());
        }

        log.WriteLine("Kill switch is PAUSED until reboot or enable: traffic may go past the tunnel.");
        return 0;
    }

    /// <summary>Removes every filter for good: the kill switch stays off after a reboot too.</summary>
    public void Remove()
    {
        RequireAdmin();
        Wfp.Remove(WfpKeys.Production);
        log.WriteLine("Kill switch filters removed: OFF, also after reboot.");
    }

    /// <summary>Installed filters compared with the plan for the programs on disk now.</summary>
    /// <returns>0 on and as planned, 1 on but different from the plan, 2 off or paused.</returns>
    public int Status()
    {
        var installed = Wfp.Read(WfpKeys.Production);
        if (installed is null || installed.Count == 0)
        {
            log.WriteLine("Kill switch: OFF");
            return 2;
        }

        var plan = CurrentPlan();
        var pause = FilterPlan.Pause();
        int diffs = 0;
        foreach (var f in installed)
        {
            var p = plan.Concat(pause).FirstOrDefault(x => x.Index == f.Index);
            string mark = p is not null && p.Name == f.Name && p.Version == f.Version && p.Lifetime == f.Lifetime &&
                          p.Weight == f.Weight && p.Action == f.Action && p.Conditions.Count == f.ConditionCount && !f.Disabled
                ? "ok  " : "DIFF";
            if (mark != "ok  ")
            {
                diffs++;
            }

            log.WriteLine($"  {mark} {f.Index,2} {f.Lifetime?.ToString() ?? "?",-11} w{f.Weight,-3} {f.Action?.ToString() ?? "?",-6} " +
                          $"{f.Name} ({f.ConditionCount} conditions){(f.Disabled ? " DISABLED" : string.Empty)}");
        }

        foreach (var p in plan.Where(p => installed.All(f => f.Index != p.Index)))
        {
            diffs++;
            log.WriteLine($"  MISS {p.Index,2} {p.Lifetime,-11} w{p.Weight,-3} {p.Action,-6} {p.Name}");
        }

        if (IsPaused(installed))
        {
            log.WriteLine("Kill switch: PAUSED until reboot or enable (block filters stay in place).");
            return 2;
        }

        log.WriteLine(diffs == 0
            ? $"Kill switch: ON, {installed.Count} filters, as planned."
            : $"Kill switch: ON, {installed.Count} filters, {diffs} differ from the plan (enable replaces them).");
        return diffs == 0 ? 0 : 1;
    }

    private static bool IsPaused(IReadOnlyList<InstalledFilter> installed) =>
        installed.Any(f => f.Lifetime == FilterLifetime.UntilReboot && f.Action == FilterAction.Permit && !f.Disabled);

    /// <summary>Every bypass address must be refused by WFP, not merely time out.</summary>
    public async Task<int> CheckBypassAsync()
    {
        int result = 0;
        var addresses = PhysicalNetwork.BypassAddresses();
        if (addresses.Count == 0)
        {
            log.WriteLine("No physical network address: nothing to check.");
            return 1;
        }

        foreach (var a in addresses)
        {
            var target = a.AddressFamily == AddressFamily.InterNetworkV6 ? InternetV6 : InternetV4;
            var outcome = await Probe.ConnectAsync(a, target, ProbeTimeout).ConfigureAwait(false);
            switch (outcome)
            {
                case ProbeOutcome.Blocked:
                    log.WriteLine($"Self-test: direct traffic via {a} is blocked.");
                    break;
                case ProbeOutcome.Connected:
                    log.WriteLine($"LEAK: direct traffic via {a} reaches {target}.");
                    result = 2;
                    break;
                default:
                    log.WriteLine($"Unproven: direct traffic via {a} got {outcome}, not a WFP refusal.");
                    result = Math.Max(result, 1);
                    break;
            }
        }

        return result;
    }

    /// <summary>
    /// Proves the WFP code on a separate sublayer that only blocks TEST-NET-3 203.0.113.77, so the
    /// production filters are never touched: blocking works, a replace has no gap, and boot-time
    /// filters are accepted next to persistent ones.
    /// </summary>
    public async Task<int> WfpSelfTestAsync(int replaces)
    {
        RequireAdmin();
        var target = new IPEndPoint(IPAddress.Parse("203.0.113.77"), 443);
        var block = new FilterSpec(0, "self-test block", IpVersion.V4, FilterLifetime.Persistent, 1, FilterAction.Block,
            [new RemoteSubnetCondition(IPNetwork.Parse("203.0.113.77/32"))]);
        var shortTimeout = TimeSpan.FromMilliseconds(300);
        int result = 0;

        var before = await Probe.ConnectAsync(null, target, shortTimeout).ConfigureAwait(false);
        log.WriteLine($"Before: {target} -> {before}");
        if (before == ProbeOutcome.Blocked)
        {
            log.WriteLine("Already blocked before the test: run 'ks wfp-selftest --cleanup' and retry.");
            return 2;
        }

        using (var session = Wfp.OpenDynamicSession())
        {
            session.Install(WfpKeys.SelfTest, [block]);
            var blocked = await Probe.ConnectAsync(null, target, shortTimeout).ConfigureAwait(false);
            log.WriteLine($"Filter on: {target} -> {blocked}");
            if (blocked != ProbeOutcome.Blocked)
            {
                result = 2;
            }

            // Hammer the target while the filters are replaced: every attempt must be refused.
            using var stop = new CancellationTokenSource();
            long attempts = 0, gaps = 0;
            var hammer = Task.Run(async () =>
            {
                while (!stop.IsCancellationRequested)
                {
                    var o = await Probe.ConnectAsync(null, target, shortTimeout).ConfigureAwait(false);
                    Interlocked.Increment(ref attempts);
                    if (o != ProbeOutcome.Blocked)
                    {
                        Interlocked.Increment(ref gaps);
                    }
                }
            });
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < replaces; i++)
            {
                session.Install(WfpKeys.SelfTest, [block]);
            }

            sw.Stop();
            await stop.CancelAsync().ConfigureAwait(false);
            await hammer.ConfigureAwait(false);
            log.WriteLine($"Replace without gap: {replaces} replaces in {sw.ElapsedMilliseconds} ms, " +
                          $"{attempts} connection attempts, {gaps} got through.");
            if (gaps > 0)
            {
                result = 2;
            }

            // Pause: the permit-all on top lets the target through, enable (a replace) blocks it again.
            session.AddFilters(WfpKeys.SelfTest, FilterPlan.Pause());
            var paused = await Probe.ConnectAsync(null, target, shortTimeout).ConfigureAwait(false);
            session.Install(WfpKeys.SelfTest, [block]);
            var resumed = await Probe.ConnectAsync(null, target, shortTimeout).ConfigureAwait(false);
            log.WriteLine($"Pause: {target} -> {paused}; after replace -> {resumed}");
            if (paused == ProbeOutcome.Blocked || resumed != ProbeOutcome.Blocked)
            {
                result = 2;
            }
        }

        var after = await Probe.ConnectAsync(null, target, shortTimeout).ConfigureAwait(false);
        log.WriteLine($"Session closed: {target} -> {after} (filters of a dynamic session are gone)");
        if (after == ProbeOutcome.Blocked)
        {
            result = 2;
        }

        // Boot-time twin next to a persistent filter, under a persistent provider and sublayer,
        // as the production plan does. The test filters block only 203.0.113.77.
        var bootTwin = block with { Index = 1, Name = "self-test boot block", Lifetime = FilterLifetime.BootTime };
        try
        {
            Wfp.Install(WfpKeys.SelfTest, [block, bootTwin]);
            var read = Wfp.Read(WfpKeys.SelfTest) ?? [];
            foreach (var f in read)
            {
                log.WriteLine($"Persistent test: {f.Index} {f.Lifetime} {f.Action} {f.Name}{(f.Disabled ? " DISABLED" : string.Empty)}");
            }

            bool ok = read.Any(f => f.Lifetime == FilterLifetime.Persistent) && read.Any(f => f.Lifetime == FilterLifetime.BootTime);
            log.WriteLine(ok ? "Boot-time filter accepted next to a persistent one." : "Boot-time filter was not read back.");
            if (!ok)
            {
                result = 2;
            }
        }
        catch (WfpException e)
        {
            log.WriteLine($"Boot-time filter refused: {e.Message}");
            result = 2;
        }
        finally
        {
            Wfp.Remove(WfpKeys.SelfTest);
        }

        log.WriteLine(Wfp.Read(WfpKeys.SelfTest) is null ? "Test objects removed." : "Test objects are still there!");
        log.WriteLine(result == 0 ? "WFP self-test passed." : "WFP self-test FAILED.");
        return result;
    }

    public static void RemoveSelfTestObjects() => Wfp.Remove(WfpKeys.SelfTest);

    /// <summary>
    /// Tries to go out directly from every bypass address as often as it can, for the given time.
    /// Run it while enabling: any attempt that gets through is a gap.
    /// </summary>
    public async Task<int> LeakWatchAsync(TimeSpan duration, int workers)
    {
        var addresses = PhysicalNetwork.BypassAddresses();
        if (addresses.Count == 0)
        {
            log.WriteLine("No physical network address to watch.");
            return 1;
        }

        log.WriteLine($"Watching {string.Join(", ", addresses)} for {duration.TotalSeconds:0} s with {workers} workers...");
        var counts = new long[Enum.GetValues<ProbeOutcome>().Length];
        using var stop = new CancellationTokenSource(duration);
        var tasks = Enumerable.Range(0, workers).Select(w => Task.Run(async () =>
        {
            int i = w;
            while (!stop.IsCancellationRequested)
            {
                var a = addresses[i++ % addresses.Count];
                var target = a.AddressFamily == AddressFamily.InterNetworkV6 ? InternetV6 : InternetV4;
                var o = await Probe.ConnectAsync(a, target, TimeSpan.FromSeconds(1)).ConfigureAwait(false);
                Interlocked.Increment(ref counts[(int)o]);
                if (o == ProbeOutcome.Connected)
                {
                    lock (log)
                    {
                        log.WriteLine($"{DateTime.Now:HH:mm:ss.fff} LEAK via {a}");
                    }
                }
            }
        }));
        await Task.WhenAll(tasks).ConfigureAwait(false);

        long total = counts.Sum();
        log.WriteLine($"Attempts: {total}; " + string.Join(", ", Enum.GetValues<ProbeOutcome>().Select(o => $"{o}: {counts[(int)o]}")));
        return counts[(int)ProbeOutcome.Connected] > 0 ? 2 : 0;
    }

    private static async Task<bool> TunnelWorksAsync()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        try
        {
            using var r = await http.GetAsync(TunnelCheckUri).ConfigureAwait(false);
            return r.IsSuccessStatusCode;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }

    private async Task<bool> WaitForTunnelAsync(TimeSpan limit)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < limit)
        {
            if (PhysicalNetwork.TunnelUp() && await TunnelWorksAsync().ConfigureAwait(false))
            {
                log.WriteLine($"Tunnel is up after {sw.Elapsed.TotalSeconds:0} s.");
                return true;
            }

            await Task.Delay(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }

        return false;
    }

    private static void RequireAdmin()
    {
        if (!IsAdmin())
        {
            throw new UnauthorizedAccessException("Run as Administrator.");
        }
    }

    /// <summary>One line for the log: shows whether boot-time filters survived the filter service start.</summary>
    public static string DescribeState(IReadOnlyList<InstalledFilter>? filters) => filters is null or { Count: 0 }
        ? "off"
        : $"on, {filters.Count} filters: {filters.Count(f => f.Lifetime == FilterLifetime.Persistent)} persistent, " +
          $"{filters.Count(f => f.Lifetime == FilterLifetime.BootTime)} boot-time, {filters.Count(f => f.Disabled)} disabled" +
          (IsPaused(filters) ? ", PAUSED" : string.Empty);

    private static string Describe(FilterSpec f) => f.Conditions.Count == 0 ? "everything" : string.Join(" ", f.Conditions.Select(c => c switch
    {
        AppCondition a => Path.GetFileName(a.Path),
        RemoteSubnetCondition s => s.Network.ToString(),
        RemotePortCondition p => $"port {p.Port}",
        NotInterfaceTypeCondition t => $"not if-type {t.InterfaceType}",
        _ => c.ToString(),
    }));
}
