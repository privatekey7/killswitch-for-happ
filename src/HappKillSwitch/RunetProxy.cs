using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HappKillSwitch;

/// <summary>A connected physical adapter as a candidate for the Runet window.</summary>
public sealed record PhysicalAdapter(string Name, bool HasIPv4Gateway, bool IsWireless, long Speed);

/// <summary>Adapter choice and xray config of the Runet window proxy.</summary>
public static class RunetConfig
{
    /// <summary>
    /// Yandex DNS over HTTPS: the kill switch blocks ports 53 and 853 outside the tunnel for every
    /// program, this proxy included. The host is pinned to its IPs, so no plain DNS is needed to reach it.
    /// </summary>
    private const string DohHost = "common.dot.dns.yandex.net";
    private static readonly string[] DohAddresses = ["77.88.8.8", "77.88.8.1"];

    /// <summary>
    /// The adapter that reaches the internet; the cable wins over Wi-Fi, as in Windows. Null: no network.
    /// </summary>
    public static string? Choose(IEnumerable<PhysicalAdapter> adapters) =>
        adapters.Where(a => a.HasIPv4Gateway)
            .OrderBy(a => a.IsWireless)
            .ThenByDescending(a => a.Speed)
            .ThenBy(a => a.Name, StringComparer.Ordinal)
            .FirstOrDefault()?.Name;

    public static string? CurrentAdapter() => Choose(PhysicalNetwork.Adapters().Select(n => new PhysicalAdapter(
        n.Name,
        n.GetIPProperties().GatewayAddresses.Any(g =>
            g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)),
        n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211,
        n.Speed)));

    /// <summary>
    /// SOCKS5 on loopback, everything out through the given adapter: sockopt.interface binds every
    /// outgoing socket to it, so nothing enters the Happ TUN adapter or takes another path.
    /// </summary>
    public static string Json(string adapter, int port) => new JsonObject
    {
        ["log"] = new JsonObject { ["loglevel"] = "warning", ["access"] = "none" },
        ["dns"] = new JsonObject
        {
            ["hosts"] = new JsonObject { [DohHost] = new JsonArray([.. DohAddresses.Select(a => JsonValue.Create(a))]) },
            // https:// (not https+local://) goes through the outbound below, so bound to the adapter too.
            ["servers"] = new JsonArray($"https://{DohHost}/dns-query"),
            ["queryStrategy"] = "UseIPv4",
        },
        ["inbounds"] = new JsonArray(new JsonObject
        {
            ["tag"] = "runet",
            ["listen"] = "127.0.0.1",
            ["port"] = port,
            ["protocol"] = "socks",
            ["settings"] = new JsonObject { ["auth"] = "noauth", ["udp"] = false },
        }),
        ["outbounds"] = new JsonArray(new JsonObject
        {
            ["tag"] = "direct",
            ["protocol"] = "freedom",
            ["streamSettings"] = new JsonObject
            {
                ["sockopt"] = new JsonObject { ["interface"] = adapter, ["domainStrategy"] = "UseIPv4" },
            },
        }),
    }.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
}

/// <summary>
/// Keeps the Runet window proxy running on the adapter that has the internet: pull the cable and it
/// restarts on Wi-Fi. It touches no filters: the kill switch does not depend on the adapter and holds
/// the rest of the PC meanwhile. The SYSTEM task "Kill Switch for Happ Runet proxy" runs it.
/// </summary>
public sealed class RunetProxyHost(string exe, string configPath, int port, Func<string?> currentAdapter, TextWriter log) : IDisposable
{
    private static readonly TimeSpan Poll = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan CrashPause = TimeSpan.FromSeconds(30);

    private readonly ChildJob job = new();
    private Process? proxy;
    private string? adapter;

    /// <summary>
    /// Copies Happ's xray under our name into the admin-only folder: the kill switch lets that path out.
    /// Repeated at every start, so a Happ update reaches the proxy too.
    /// </summary>
    public static void InstallExe()
    {
        string source = Path.Combine(Programs.HappDir(), @"core\xray.exe");
        var from = new FileInfo(source);
        var to = new FileInfo(Programs.RunetProxy);
        if (!from.Exists)
        {
            throw new FileNotFoundException($"Happ xray not found: {source}");
        }

        if (to.Exists && to.Length == from.Length && to.LastWriteTimeUtc == from.LastWriteTimeUtc)
        {
            return;
        }

        Directory.CreateDirectory(to.DirectoryName!);
        from.CopyTo(to.FullName, overwrite: true);
    }

    public async Task RunAsync(CancellationToken stop)
    {
        try
        {
            while (true)
            {
                bool crashed = Step();
                await Task.Delay(crashed ? CrashPause : Poll, stop).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            StopProxy();
        }
    }

    /// <returns>True when the proxy had exited by itself; the next step starts it again.</returns>
    private bool Step()
    {
        if (proxy is { HasExited: true })
        {
            log.WriteLine($"Runet proxy exited (code {proxy.ExitCode}).");
            StopProxy();
            return true;
        }

        string? now = currentAdapter();
        if (now == adapter)
        {
            return false;
        }

        StopProxy();
        if (now is null)
        {
            log.WriteLine("Runet proxy: no physical network.");
            return false;
        }

        File.WriteAllText(configPath, RunetConfig.Json(now, port));   // UTF-8 without a BOM: xray rejects one
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
        foreach (string a in new[] { "run", "-c", configPath })
        {
            psi.ArgumentList.Add(a);
        }

        proxy = Process.Start(psi) ?? throw new InvalidOperationException("xray did not start.");
        job.Add(proxy);
        adapter = now;
        log.WriteLine($"Runet proxy: 127.0.0.1:{port} via '{now}' (pid {proxy.Id}).");
        return false;
    }

    private void StopProxy()
    {
        if (proxy is not null)
        {
            try
            {
                proxy.Kill();
                proxy.WaitForExit(5000);
            }
            catch (Exception e) when (e is InvalidOperationException or Win32Exception)
            {
                // Already gone.
            }

            proxy.Dispose();
        }

        proxy = null;
        adapter = null;
    }

    public void Dispose()
    {
        StopProxy();
        job.Dispose();
    }
}
