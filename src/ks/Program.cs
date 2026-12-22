using KillSwitchApp = HappKillSwitch.KillSwitch;

const string Usage = """
    ks - Kill Switch for Happ (Windows Filtering Platform)

      ks plan                    filters that enable would install now (no admin)
      ks status                  installed filters compared with the plan (admin)
      ks enable                  install filters in one transaction, then self-test (admin, Happ connected)
      ks enable --boot           at startup: install without waiting for Happ, self-test later, never remove
      ks disable                 pause until reboot or enable: block filters stay, a reboot protects at once (admin)
      ks remove                  remove all filters for good, also after reboot (admin)
      ks runet-install           copy the Runet window proxy from Happ; enable then lets it out (admin)
      ks runet-proxy             run that proxy on the adapter with the internet (the task runs it)
      ks check                   direct traffic past the tunnel must be refused (no admin)
      ks leak-watch [seconds]    hammer the direct path; run it while enabling (no admin)
      ks wfp-selftest [replaces] prove the WFP code on a test sublayer for 203.0.113.77 only (admin)
      ks wfp-selftest --cleanup  remove leftover test objects (admin)

    Exit code: 0 OK, 1 unproven or differs, 2 failure or leak.
    """;

if (args is ["enable", "--boot"])
{
    return await BootEnableAsync();
}

if (args is ["runet-proxy"])
{
    return await RunetProxyAsync();
}

var ks = new KillSwitchApp(Console.Out);
try
{
    return args switch
    {
        ["plan"] => Plan(),
        ["status"] => ks.Status(),
        ["enable"] => await ks.EnableAsync(boot: false),
        ["disable"] => ks.Disable(),
        ["remove"] => Remove(),
        ["runet-install"] => RunetInstall(),
        ["check"] => await ks.CheckBypassAsync(),
        ["leak-watch"] => await ks.LeakWatchAsync(TimeSpan.FromSeconds(30), 4),
        ["leak-watch", var s] when int.TryParse(s, out int sec) && sec > 0 => await ks.LeakWatchAsync(TimeSpan.FromSeconds(sec), 4),
        ["wfp-selftest"] => await ks.WfpSelfTestAsync(200),
        ["wfp-selftest", "--cleanup"] => Cleanup(),
        ["wfp-selftest", var n] when int.TryParse(n, out int r) && r > 0 => await ks.WfpSelfTestAsync(r),
        _ => Help(),
    };
}
catch (Exception e) when (e is UnauthorizedAccessException or HappKillSwitch.WfpException or IOException)
{
    Console.Error.WriteLine(e.Message);
    return 2;
}

// The SYSTEM task runs without a console: everything also goes to the log in ProgramData.
// No log folder (not installed by Setup) means console only: the folder must not be created
// here with default ProgramData rights, where a user could plant a link in place of the file.
static async Task<int> BootEnableAsync()
{
    using TextWriter? file = Directory.Exists(Path.GetDirectoryName(HappKillSwitch.LogFile.DefaultPath))
        ? HappKillSwitch.LogFile.OpenAppend(HappKillSwitch.LogFile.DefaultPath)
        : null;
    using TextWriter log = file is null ? TextWriter.Synchronized(Console.Out) : TextWriter.Synchronized(new HappKillSwitch.TeeWriter(Console.Out, file));
    log.WriteLine($"enable --boot (pid {Environment.ProcessId})");
    try
    {
        int rc = await new KillSwitchApp(log).EnableAsync(boot: true);
        log.WriteLine($"exit {rc}");
        return rc;
    }
    catch (Exception e)
    {
        log.WriteLine($"FAILED: {e}");
        return 2;
    }
}

// Its own log: killswitch.log is held open by 'enable --boot' at the same moment, at startup.
static async Task<int> RunetProxyAsync()
{
    string path = Path.Combine(Path.GetDirectoryName(HappKillSwitch.LogFile.DefaultPath)!, "runet.log");
    using TextWriter log = Directory.Exists(Path.GetDirectoryName(path)) ? HappKillSwitch.LogFile.OpenAppend(path) : TextWriter.Null;
    try
    {
        try
        {
            HappKillSwitch.RunetProxyHost.InstallExe();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException && File.Exists(HappKillSwitch.Programs.RunetProxy))
        {
            log.WriteLine($"Keeping the present proxy: {e.Message}");
        }

        string config = Path.Combine(Path.GetDirectoryName(HappKillSwitch.Programs.RunetProxy)!, "config.json");
        using var host = new HappKillSwitch.RunetProxyHost(HappKillSwitch.Programs.RunetProxy, config,
            HappKillSwitch.Installed.RunetProxyPort, HappKillSwitch.RunetConfig.CurrentAdapter, log);
        await host.RunAsync(CancellationToken.None);
        return 0;
    }
    catch (Exception e)
    {
        log.WriteLine($"FAILED: {e}");
        return 2;
    }
}

int RunetInstall()
{
    HappKillSwitch.RunetProxyHost.InstallExe();
    return 0;
}

int Plan()
{
    ks.PrintPlan();
    return 0;
}

int Remove()
{
    ks.Remove();
    return 0;
}

int Cleanup()
{
    if (!KillSwitchApp.IsAdmin())
    {
        throw new UnauthorizedAccessException("Run as Administrator.");
    }

    KillSwitchApp.RemoveSelfTestObjects();
    Console.WriteLine("Test objects removed.");
    return 0;
}

int Help()
{
    Console.WriteLine(Usage);
    return args.Length == 0 ? 0 : 1;
}
