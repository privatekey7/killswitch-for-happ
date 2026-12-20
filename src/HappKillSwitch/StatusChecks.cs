using System.Net;
using System.Net.Sockets;

namespace HappKillSwitch;

/// <summary>Where install.ps1 installs things. Same paths as lib\KillSwitchTask.psm1.</summary>
public static class Installed
{
    /// <summary>Admin-only folder: the tray elevates ks.exe from here, never from a user-writable copy.</summary>
    public static readonly string Dir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"HappKillSwitch\killswitch");

    public static readonly string KsExe = Path.Combine(Dir, "ks.exe");

    public static readonly string CheckExitScript = Path.Combine(Dir, "check-exit.ps1");

    public const string TaskName = "Kill Switch for Happ";

    public const int RunetProxyPort = 10818;
}

/// <summary>
/// The facts the tray shows, measured rather than read from settings: a direct connect past the
/// tunnel, a request through the tunnel, the exit as Cloudflare sees it. No admin needed.
/// </summary>
public sealed class StatusChecks : IDisposable
{
    private static readonly Uri TunnelCheckUri = new("https://www.gstatic.com/generate_204");
    private static readonly Uri ExitTraceUri = new("https://1.1.1.1/cdn-cgi/trace");
    private static readonly Uri RunetTraceUri = new("https://www.cloudflare.com/cdn-cgi/trace");
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(3);

    private readonly HttpClient direct = new(new SocketsHttpHandler { UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(5) })
    {
        Timeout = TimeSpan.FromSeconds(10),
    };

    private readonly HttpClient runet = new(new SocketsHttpHandler
    {
        Proxy = new WebProxy($"socks5://127.0.0.1:{Installed.RunetProxyPort}"),
        UseProxy = true,
        ConnectTimeout = TimeSpan.FromSeconds(5),
    })
    {
        Timeout = TimeSpan.FromSeconds(15),
    };

    /// <summary>Folds probe outcomes: any connect is a hole, all refused is on, the rest proves nothing.</summary>
    public static Protection Fold(IReadOnlyCollection<ProbeOutcome> outcomes)
    {
        ArgumentNullException.ThrowIfNull(outcomes);
        if (outcomes.Contains(ProbeOutcome.Connected))
        {
            return Protection.Off;
        }

        return outcomes.Count > 0 && outcomes.All(o => o == ProbeOutcome.Blocked) ? Protection.On : Protection.Unknown;
    }

    /// <summary>A direct connect from every physical address; WFP refuses it at once when the kill switch holds.</summary>
    public static async Task<Protection> ProtectionAsync()
    {
        var addresses = PhysicalNetwork.BypassAddresses();
        var outcomes = await Task.WhenAll(addresses.Select(a => Probe.ConnectAsync(
            a, a.AddressFamily == AddressFamily.InterNetworkV6 ? KillSwitch.InternetV6 : KillSwitch.InternetV4, ProbeTimeout)))
            .ConfigureAwait(false);
        return Fold(outcomes);
    }

    /// <summary>The Happ adapter is up and a request through it gets an answer.</summary>
    public async Task<bool> TunnelWorksAsync()
    {
        if (!PhysicalNetwork.TunnelUp())
        {
            return false;
        }

        try
        {
            using var r = await direct.GetAsync(TunnelCheckUri).ConfigureAwait(false);
            return r.IsSuccessStatusCode;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }

    public async Task<ExitInfo?> ExitAsync() => CloudflareTrace.Parse(await TraceAsync(direct, ExitTraceUri).ConfigureAwait(false));

    /// <summary>The Runet window: its SOCKS proxy must exit in Russia.</summary>
    public async Task<RunetInfo> RunetAsync()
    {
        if (!File.Exists(Programs.RunetProxy))
        {
            return new RunetInfo(RunetState.NotInstalled);
        }

        var exit = CloudflareTrace.Parse(await TraceAsync(runet, RunetTraceUri).ConfigureAwait(false));
        return exit switch
        {
            null => new RunetInfo(RunetState.NoAnswer),
            { Country: "RU" } => new RunetInfo(RunetState.Works, exit),
            _ => new RunetInfo(RunetState.NotRussia, exit),
        };
    }

    private static async Task<string?> TraceAsync(HttpClient http, Uri uri)
    {
        try
        {
            return await http.GetStringAsync(uri).ConfigureAwait(false);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            return null;
        }
    }

    public void Dispose()
    {
        direct.Dispose();
        runet.Dispose();
    }
}
