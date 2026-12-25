using System.Diagnostics;
using System.Net.NetworkInformation;

namespace HappKillSwitch.Tray;

/// <summary>
/// The tray icon: colour by measured state, tooltip with the exit, a menu to turn protection on
/// (the SYSTEM task, no UAC) or off (ks.exe disable through UAC), notifications only on events.
/// Everything runs on the UI thread; the checks are asynchronous I/O and never block it.
/// </summary>
internal sealed class TrayApp : ApplicationContext, ITrayHost
{
    private static readonly TimeSpan FastPeriod = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan SlowPeriod = TimeSpan.FromMinutes(5);
    /// <summary>The Runet proxy may still be starting (sign-in, setup, another network): ask again soon.</summary>
    private static readonly TimeSpan RetryPeriod = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan EnableWait = TimeSpan.FromSeconds(30);
    private static readonly string LogPath =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HappKillSwitch", "tray.log");
    private static readonly string SettingsPath = Path.Combine(Path.GetDirectoryName(LogPath)!, "tray.json");

    private readonly NotifyIcon icon;
    private readonly ContextMenuStrip menu = new();
    private readonly ToolStripMenuItem headline = new() { Enabled = false };
    private readonly ToolStripMenuItem exitLine = new() { Enabled = false };
    private readonly ToolStripMenuItem runetLine = new() { Enabled = false };
    private readonly ToolStripMenuItem enableItem = new("Включить защиту");
    private readonly ToolStripMenuItem disableItem = new("Выключить защиту до перезагрузки…");
    private readonly ToolStripMenuItem runetItem = new("Открыть «Окно в Рунет»");
    private readonly LanguageItems language;
    private readonly UpdateItem update;
    private readonly Font bold;
    private readonly Bitmap shield;
    private readonly TrayIcons icons = new();
    private readonly StatusChecks checks = new();
    private readonly TrayEventDetector detector = new();
    private readonly System.Windows.Forms.Timer timer = new() { Interval = (int)FastPeriod.TotalMilliseconds };
    private readonly SynchronizationContext ui;
    private readonly TextWriter log;

    private TraySnapshot? last;
    private ExitInfo? exit;
    private RunetInfo runet = new(RunetState.Unchecked);
    private long slowDue;
    private bool refreshing;
    private bool busy;
    private int promoteTries;

    public TrayApp()
    {
        // Creating a control installs the WinForms context: network events are posted back through it.
        ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        log = OpenLog();
        Settings = TraySettings.Load(SettingsPath);
        bold = new Font(menu.Font, FontStyle.Bold);
        headline.Font = bold;
        using (var stock = SystemIcons.GetStockIcon(StockIconId.Shield, StockIconOptions.SmallIcon))
        {
            shield = stock.ToBitmap();
        }

        disableItem.Image = shield;
        language = new LanguageItems(this);
        update = new UpdateItem(this, shield);
        enableItem.Click += (_, _) => Run(EnableAsync);
        disableItem.Click += (_, _) => Run(DisableAsync);
        runetItem.Click += (_, _) => Run(OpenRunetAsync);
        menu.Items.AddRange(new ToolStripItem[]
        {
            headline, exitLine, runetLine, language.Line,
            new ToolStripSeparator(),
            enableItem, disableItem,
            new ToolStripSeparator(),
            new ToolStripMenuItem("Проверить утечки", null, (_, _) => OpenLeakReport()),
            language.Fix, language.Cancel, language.Guide, language.Always,
            runetItem,
            new ToolStripMenuItem("Открыть журнал", null, (_, _) => OpenLogFile()),
            new ToolStripSeparator(),
            update.Item,
            new ToolStripMenuItem("Убрать значок (защита останется)", null, (_, _) => ExitThread()),
        });

        icon = new NotifyIcon { ContextMenuStrip = menu, Icon = icons[TrayLevel.Gray], Text = "Проверяю…", Visible = true };
        icon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                Run(() => RefreshAsync(slow: true));
            }
        };
        headline.Text = "Проверяю…";
        exitLine.Visible = runetLine.Visible = runetItem.Visible = false;

        timer.Tick += (_, _) => Run(() => RefreshAsync(slow: false));
        timer.Start();
        NetworkChange.NetworkAddressChanged += OnNetworkChanged;
        Log($"Tray started (pid {Environment.ProcessId}).");
        update.GreetNewVersion();
        Run(() => RefreshAsync(slow: true));
    }

    public TraySettings Settings { get; private set; }

    public void Remember(TraySettings settings)
    {
        Settings = settings;
        try
        {
            settings.Save(SettingsPath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log($"Settings not saved: {e.Message}");
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
            timer.Dispose();
            language.Dispose();
            update.Dispose();
            icon.Visible = false;
            icon.Dispose();
            menu.Dispose();
            bold.Dispose();
            shield.Dispose();
            icons.Dispose();
            checks.Dispose();
            Log("Tray closed.");
            log.Dispose();
        }

        base.Dispose(disposing);
    }

    private void OnNetworkChanged(object? sender, EventArgs e) =>
        ui.Post(_ => Run(() => RefreshAsync(slow: false)), null);

    /// <summary>Runs a menu or timer action; an exception goes to the log instead of killing the tray.</summary>
    public async void Run(Func<Task> action)
    {
        try
        {
            await action().ConfigureAwait(true);
        }
        catch (Exception e)
        {
            Log($"ERROR: {e}");
        }
    }

    private async Task RefreshAsync(bool slow)
    {
        if (refreshing)
        {
            return;
        }

        refreshing = true;
        try
        {
            var protectionTask = StatusChecks.ProtectionAsync();
            bool tunnel = await checks.TunnelWorksAsync().ConfigureAwait(true);
            var protection = await protectionTask.ConfigureAwait(true);

            // The exit and the Runet window change rarely: every few minutes, on demand, or when the tunnel flips.
            if (slow || Environment.TickCount64 >= slowDue || last is null || last.TunnelWorks != tunnel)
            {
                var exitTask = checks.ExitAsync();
                runet = await checks.RunetAsync().ConfigureAwait(true);
                exit = await exitTask.ConfigureAwait(true);
                var next = runet.State == RunetState.NoAnswer ? RetryPeriod : SlowPeriod;
                slowDue = Environment.TickCount64 + (long)next.TotalMilliseconds;
            }

            Apply(new TraySnapshot(protection, tunnel, exit, runet));
            Run(() => language.RefreshAsync(now: false));
            if (tunnel)
            {
                Run(update.RefreshAsync);
            }
        }
        finally
        {
            refreshing = false;
        }
    }

    private void Apply(TraySnapshot s)
    {
        if (last is null || last.Level != s.Level)
        {
            Log($"State: {s.Level} (protection {s.Protection}, tunnel {(s.TunnelWorks ? "works" : "down")}, " +
                $"exit {s.Exit?.Ip ?? "-"} {s.Exit?.Country}, runet {s.Runet.State})");
        }

        Render(s);
        PromoteIcon();
        foreach (var e in detector.Next(s))
        {
            var (title, text) = TrayText.Describe(e);
            Log($"Event: {e.Kind}{(e.Kind == TrayEventKind.VpnDown ? $" (protected: {e.Protected})" : string.Empty)}");
            Notify(title, text, e.Kind == TrayEventKind.VpnBack ? ToolTipIcon.Info : ToolTipIcon.Warning);
        }
    }

    /// <summary>Shows a snapshot; unlike <see cref="Apply"/> it does not count as a new measurement.</summary>
    private void Render(TraySnapshot s)
    {
        last = s;
        icon.Icon = icons[s.Level];
        icon.Text = TrayText.Tooltip(s);
        headline.Text = TrayText.Headline(s);
        SetLine(exitLine, TrayText.ExitLine(s));
        string? runetText = TrayText.RunetLine(s.Runet);
        SetLine(runetLine, runetText);
        runetItem.Visible = runetText is not null; // An optional module: no trace of it where it is not installed.
        if (!busy)
        {
            // Unknown (no network) shows both: the filters may still hold, and pausing must stay one click away.
            enableItem.Visible = s.Protection != Protection.On;
            disableItem.Visible = s.Protection != Protection.Off;
        }
    }

    /// <summary>A few tries over the first refreshes: Explorer registers the icon a little after it appears.</summary>
    private void PromoteIcon()
    {
        if (promoteTries < 0 || ++promoteTries > 6)
        {
            return;
        }

        try
        {
            if (TrayVisibility.PromoteOnce())
            {
                promoteTries = -1;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Log($"Icon not promoted to the taskbar: {e.Message}");
            promoteTries = -1;
        }
    }

    private async Task EnableAsync()
    {
        if (busy)
        {
            return;
        }

        SetBusy(true, "Включаю защиту…");
        try
        {
            Log("Enable: starting the task.");
            int rc = await KsCommands.StartEnableTaskAsync().ConfigureAwait(true);
            if (rc != 0)
            {
                Log($"Enable: schtasks exit {rc}.");
                Notify("Защита не включилась", $"Не запускается задача «{Installed.TaskName}». Переустановите Kill Switch for Happ.", ToolTipIcon.Error);
                return;
            }

            // The task installs the filters within seconds; it then waits for the tunnel on its own.
            bool on = false;
            var sw = Stopwatch.StartNew();
            while (!on && sw.Elapsed < EnableWait)
            {
                await Task.Delay(1000).ConfigureAwait(true);
                on = await StatusChecks.ProtectionAsync().ConfigureAwait(true) == Protection.On;
            }

            busy = false;
            await RefreshAsync(slow: true).ConfigureAwait(true);
            if (on)
            {
                detector.CancelPause(); // Also when no refresh caught the pause itself: it must not hide a later leak.
                Log($"Enable: protection on after {sw.Elapsed.TotalSeconds:0} s.");
                Notify("Защита включена", last?.TunnelWorks == true
                    ? "Без VPN интернета не будет: утечки исключены."
                    : "VPN не подключён: интернет появится, когда подключится Happ.", ToolTipIcon.Info);
            }
            else
            {
                Log($"Enable: protection not on after {EnableWait.TotalSeconds:0} s. Task log:");
                CopyTaskLogTail();
                Notify("Защита не включилась", "Подробности в журнале (меню значка).", ToolTipIcon.Error);
            }
        }
        finally
        {
            SetBusy(false, null);
        }
    }

    private async Task DisableAsync()
    {
        if (busy)
        {
            return;
        }

        SetBusy(true, "Выключаю защиту…");
        try
        {
            // Expect the change before it happens: a refresh may see it before this method resumes.
            detector.MarkPausedByUser();
            var (result, code) = await KsCommands.DisableAsync().ConfigureAwait(true);
            Log($"Disable: {result} (exit {code}).");
            if (result != DisableResult.Paused)
            {
                detector.CancelPause();
            }

            if (result == DisableResult.Paused)
            {
                Notify("Kill Switch выключен", "До перезагрузки или до «Включить защиту». Трафик может идти мимо VPN.", ToolTipIcon.Warning);
            }
            else if (result == DisableResult.Failed)
            {
                Notify("Не удалось выключить", $"ks.exe вернул код {code}. Подробности в журнале.", ToolTipIcon.Error);
            }

            busy = false;
            await RefreshAsync(slow: false).ConfigureAwait(true);
        }
        finally
        {
            SetBusy(false, null);
        }
    }

    private async Task OpenRunetAsync()
    {
        if (!RunetLauncher.Open())
        {
            Notify("Окно в Рунет", RunetLauncher.NoBrowser, ToolTipIcon.Warning);
            return;
        }

        runet = await checks.RunetAsync().ConfigureAwait(true);
        if (last is not null)
        {
            Render(last with { Runet = runet });
        }

        if (runet.State != RunetState.Works)
        {
            Notify("Окно в Рунет", TrayText.RunetLine(runet) ?? "Не установлено на этом ПК.", ToolTipIcon.Warning);
        }
    }

    private void OpenLeakReport()
    {
        if (!File.Exists(Installed.CheckExitScript))
        {
            Notify("Проверка не установлена", "Нет check-exit.ps1. Переустановите Kill Switch for Happ.", ToolTipIcon.Error);
            return;
        }

        KsCommands.OpenLeakReport();
    }

    private void OpenLogFile()
    {
        log.Flush();
        if (File.Exists(LogPath))
        {
            KsCommands.Open(LogPath);
        }
    }

    private void SetBusy(bool value, string? text)
    {
        busy = value;
        enableItem.Enabled = disableItem.Enabled = !value;
        if (text is not null)
        {
            headline.Text = text;
        }
        else if (last is not null)
        {
            Render(last);
        }
    }

    private static void SetLine(ToolStripMenuItem item, string? text)
    {
        item.Visible = text is not null;
        item.Text = text ?? string.Empty;
    }

    public void Notify(string title, string text, ToolTipIcon kind) => icon.ShowBalloonTip(10_000, title, text, kind);

    private void CopyTaskLogTail()
    {
        try
        {
            using var fs = new FileStream(LogFile.DefaultPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(fs);
            foreach (var line in reader.ReadToEnd().Split('\n').TakeLast(12))
            {
                Log($"  | {line.TrimEnd()}");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log($"  (task log unreadable: {e.Message})");
        }
    }

    public void Log(string line)
    {
        try
        {
            log.WriteLine(line);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException)
        {
            // A full disk must not take the tray down.
        }
    }

    private static TextWriter OpenLog()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
            return LogFile.OpenAppend(LogPath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return TextWriter.Null;
        }
    }
}
