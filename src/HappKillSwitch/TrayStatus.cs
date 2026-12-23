namespace HappKillSwitch;

/// <summary>Whether direct traffic past the tunnel is refused, as measured by a real connect.</summary>
public enum Protection
{
    /// <summary>Every physical address was refused by WFP: the kill switch holds.</summary>
    On,

    /// <summary>At least one direct connect went through: the kill switch is off or paused.</summary>
    Off,

    /// <summary>No physical network, or no clear answer: nothing proven either way.</summary>
    Unknown,
}

/// <summary>Tray icon colour.</summary>
public enum TrayLevel
{
    /// <summary>VPN and the kill switch both work.</summary>
    Green,

    /// <summary>Kill switch holds, tunnel is down: no internet, no leak.</summary>
    Yellow,

    /// <summary>Kill switch is off: traffic may go past the tunnel.</summary>
    Red,

    /// <summary>No network to check against.</summary>
    Gray,
}

public enum RunetState { NotInstalled, Unchecked, Works, NotRussia, NoAnswer }

/// <summary>Exit as a Cloudflare trace shows it.</summary>
public sealed record ExitInfo(string Ip, string Country);

public sealed record RunetInfo(RunetState State, ExitInfo? Exit = null);

public sealed record TraySnapshot(Protection Protection, bool TunnelWorks, ExitInfo? Exit, RunetInfo Runet)
{
    public TrayLevel Level => Protection switch
    {
        Protection.Off => TrayLevel.Red,
        Protection.On => TunnelWorks ? TrayLevel.Green : TrayLevel.Yellow,
        _ => TrayLevel.Gray,
    };
}

public enum TrayEventKind
{
    /// <summary>The tunnel stopped working (seen twice in a row).</summary>
    VpnDown,

    /// <summary>The tunnel works again after a <see cref="VpnDown"/>.</summary>
    VpnBack,

    /// <summary>Direct traffic got through while nobody paused the kill switch.</summary>
    Leak,
}

/// <param name="Protected">For <see cref="TrayEventKind.VpnDown"/>: the kill switch held at that moment.</param>
public sealed record TrayEvent(TrayEventKind Kind, bool Protected = false);

/// <summary>
/// Turns a stream of snapshots into the few events worth a notification. One failed tunnel check
/// is ignored (a slow site), two in a row are a drop. A protection that goes from on to off is a
/// leak unless the user paused it from the tray.
/// </summary>
public sealed class TrayEventDetector
{
    public const int DropAfterFailures = 2;

    private bool started;
    private bool reportedUp;
    private int failures;
    private Protection lastKnown = Protection.Unknown;
    private bool pausedByUser;

    /// <summary>The user paused the kill switch: the next on-to-off change is expected.</summary>
    public void MarkPausedByUser() => pausedByUser = true;

    /// <summary>
    /// The pause did not happen (UAC declined, ks.exe failed) or is over (enabled again): an on-to-off change is a leak again.
    /// </summary>
    public void CancelPause() => pausedByUser = false;

    public IReadOnlyList<TrayEvent> Next(TraySnapshot s)
    {
        ArgumentNullException.ThrowIfNull(s);
        var events = new List<TrayEvent>();
        if (!started)
        {
            started = true;
            reportedUp = s.TunnelWorks;
        }
        else if (s.TunnelWorks)
        {
            failures = 0;
            if (!reportedUp)
            {
                reportedUp = true;
                events.Add(new TrayEvent(TrayEventKind.VpnBack));
            }
        }
        else if (++failures >= DropAfterFailures && reportedUp)
        {
            reportedUp = false;
            events.Add(new TrayEvent(TrayEventKind.VpnDown, s.Protection == Protection.On));
        }

        // Unknown (a network blip) keeps the last known state: on, blip, off is still a leak.
        if (s.Protection == Protection.Off && lastKnown == Protection.On && !pausedByUser)
        {
            events.Add(new TrayEvent(TrayEventKind.Leak));
        }

        // Only off-to-on ends the pause: "on" is also what a refresh sees while the UAC prompt still waits.
        if (s.Protection == Protection.On && lastKnown == Protection.Off)
        {
            pausedByUser = false;
        }

        if (s.Protection != Protection.Unknown)
        {
            lastKnown = s.Protection;
        }

        return events;
    }
}

/// <summary>Texts the tray shows. Russian: the tray is for people, the code and logs stay English.</summary>
public static class TrayText
{
    /// <summary>NotifyIcon.Text refuses anything longer.</summary>
    public const int MaxTooltip = 127;

    public static string Headline(TraySnapshot s)
    {
        ArgumentNullException.ThrowIfNull(s);
        return s.Level switch
        {
            TrayLevel.Green => "VPN и защита работают",
            TrayLevel.Yellow => "VPN не подключён. Интернета нет, утечки нет",
            TrayLevel.Red => s.TunnelWorks ? "Kill Switch выключен" : "Kill Switch выключен, VPN нет",
            _ => "Нет сети: защиту не проверить",
        };
    }

    public static string? ExitLine(TraySnapshot s)
    {
        ArgumentNullException.ThrowIfNull(s);
        return s.Exit is { } e ? $"Выход: {e.Ip} {e.Country}" : null;
    }

    public static string? RunetLine(RunetInfo r)
    {
        ArgumentNullException.ThrowIfNull(r);
        return r.State switch
        {
            RunetState.Works => $"Окно в Рунет: работает{(r.Exit is { } e ? $", {e.Ip}" : string.Empty)}",
            RunetState.NotRussia => $"Окно в Рунет: выход не в РФ{(r.Exit is { } e ? $" ({e.Country})" : string.Empty)}",
            RunetState.NoAnswer => "Окно в Рунет: не отвечает",
            _ => null,
        };
    }

    public static string Tooltip(TraySnapshot s)
    {
        ArgumentNullException.ThrowIfNull(s);
        string text = string.Join('\n', new[] { Headline(s), ExitLine(s), RunetLine(s.Runet) }.OfType<string>());
        return text.Length <= MaxTooltip ? text : text[..MaxTooltip];
    }

    public static (string Title, string Text) Describe(TrayEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        return e.Kind switch
        {
            TrayEventKind.VpnDown when e.Protected => ("VPN отключился", "Kill Switch держит: интернета нет, утечки нет. Проверьте Happ."),
            TrayEventKind.VpnDown => ("VPN отключился", "Kill Switch выключен: трафик идёт напрямую, с вашим IP."),
            TrayEventKind.VpnBack => ("VPN снова работает", "Интернет идёт через VPN."),
            _ => ("Найден выход мимо VPN", "Прямое соединение прошло мимо туннеля. Включите защиту в меню значка."),
        };
    }
}

/// <summary>Cloudflare /cdn-cgi/trace: lines of key=value.</summary>
public static class CloudflareTrace
{
    public static ExitInfo? Parse(string? text)
    {
        string? ip = null, loc = null;
        foreach (var line in (text ?? string.Empty).Split('\n'))
        {
            var t = line.Trim();
            if (t.StartsWith("ip=", StringComparison.Ordinal))
            {
                ip = t[3..];
            }
            else if (t.StartsWith("loc=", StringComparison.Ordinal))
            {
                loc = t[4..];
            }
        }

        return System.Net.IPAddress.TryParse(ip, out _) && loc is { Length: 2 } && loc.All(char.IsAsciiLetterUpper)
            ? new ExitInfo(ip!, loc)
            : null;
    }
}

/// <summary>
/// Explorer stores a tray icon's program in HKCU\Control Panel\NotifyIconSettings either as a plain
/// path or with a known folder in front, such as {6D809377-...}\HappKillSwitch\... for Program Files.
/// </summary>
public static class NotifyIconPath
{
    /// <param name="resolve">Known folder id to its path (SHGetKnownFolderPath), null when unknown.</param>
    public static bool Matches(string stored, string self, Func<Guid, string?> resolve)
    {
        ArgumentNullException.ThrowIfNull(stored);
        ArgumentNullException.ThrowIfNull(self);
        ArgumentNullException.ThrowIfNull(resolve);
        string path = stored;
        int end = stored.IndexOf('}', StringComparison.Ordinal);
        if (stored.StartsWith('{') && end > 0 && Guid.TryParse(stored[..(end + 1)], out var folder))
        {
            if (resolve(folder) is not { Length: > 0 } root)
            {
                return false;
            }

            path = root.TrimEnd('\\') + stored[(end + 1)..];
        }

        return string.Equals(Path.GetFullPath(path), Path.GetFullPath(self), StringComparison.OrdinalIgnoreCase);
    }
}
