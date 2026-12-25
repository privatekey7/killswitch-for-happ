namespace HappKillSwitch.Tray;

/// <summary>
/// The menu lines about Chrome's language: finds profiles that send ru-RU, fixes them once Chrome
/// is closed (never closes it: open tabs and typed text are the user's), explains the rest.
/// </summary>
internal sealed class LanguageItems : IDisposable
{
    private static readonly TimeSpan ScanPeriod = TimeSpan.FromMinutes(5);

    /// <summary>While waiting for Chrome to close: people reopen it within seconds.</summary>
    private const int WaitPollMs = 1000;

    private readonly ITrayHost host;
    private readonly System.Windows.Forms.Timer wait = new() { Interval = WaitPollMs };
    private IReadOnlyList<ChromeProfile> found = [];
    private long scanDue;
    private long retryDue;
    private bool requested;
    private bool working;

    public LanguageItems(ITrayHost host)
    {
        this.host = host;
        Fix.Click += (_, _) => host.Run(RequestAsync);
        Cancel.Click += (_, _) =>
        {
            requested = false;
            Render();
        };
        Guide.Click += (_, _) => ShowGuide();
        Always.Click += (_, _) => host.Run(ToggleAlwaysAsync);
        wait.Tick += (_, _) => host.Run(FixClosedAsync);
        Render();
    }

    public ToolStripMenuItem Line { get; } = new() { Enabled = false };

    public ToolStripMenuItem Fix { get; } = new("Исправить язык Chrome");

    public ToolStripMenuItem Cancel { get; } = new("Не исправлять");

    public ToolStripMenuItem Guide { get; } = new("Как исправить язык Chrome…");

    public ToolStripMenuItem Always { get; } = new("Исправлять язык Chrome всегда");

    public void Dispose() => wait.Dispose();

    /// <summary>Called on every refresh of the tray; reads the profiles only every few minutes.</summary>
    public async Task RefreshAsync(bool now)
    {
        if (working || (!now && Environment.TickCount64 < scanDue))
        {
            return;
        }

        await ScanAsync().ConfigureAwait(true);
        if (found.Count == 0)
        {
            if (host.Settings.LanguageNotified)
            {
                host.Remember(host.Settings with { LanguageNotified = false });
            }
        }
        else if (!host.Settings.LanguageNotified && !(host.Settings.AlwaysFixLanguage && found.All(p => !p.SignedIn)))
        {
            host.Remember(host.Settings with { LanguageNotified = true });
            host.Notify("Chrome выдаёт сайтам Россию", "Язык ru-RU виден каждому сайту даже через VPN. Исправить можно в меню значка.", ToolTipIcon.Warning);
        }

        await FixClosedAsync().ConfigureAwait(true);
    }

    private async Task ScanAsync()
    {
        scanDue = Environment.TickCount64 + (long)ScanPeriod.TotalMilliseconds;
        var before = found;
        found = await Task.Run(() => ChromeLanguages.FindNamingRussia(ChromeLanguages.DefaultRoot)).ConfigureAwait(true);
        if (before.Count != found.Count)
        {
            host.Log($"Chrome language: {found.Count} profile(s) send ru-RU, {found.Count(p => p.SignedIn)} signed in to Google.");
        }

        Render();
    }

    private async Task RequestAsync()
    {
        requested = true;
        retryDue = 0;
        Render();
        await FixClosedAsync().ConfigureAwait(true);
    }

    private async Task ToggleAlwaysAsync()
    {
        host.Remember(host.Settings with { AlwaysFixLanguage = !host.Settings.AlwaysFixLanguage });
        requested = false;
        Render();
        await FixClosedAsync().ConfigureAwait(true);
    }

    private async Task FixClosedAsync()
    {
        var fixable = found.Where(p => !p.SignedIn).ToList();
        if (working || fixable.Count == 0 || Environment.TickCount64 < retryDue || !(requested || host.Settings.AlwaysFixLanguage)
            || ChromeLanguages.IsRunning(ChromeLanguages.DefaultRoot))
        {
            return;
        }

        working = true;
        // A profile that cannot be written must not be tried every second; success clears the pause.
        retryDue = Environment.TickCount64 + (long)ScanPeriod.TotalMilliseconds;
        try
        {
            int count = await Task.Run(() => fixable.Count(p => ChromeLanguages.Fix(ChromeLanguages.DefaultRoot, p))).ConfigureAwait(true);
            host.Log($"Chrome language: fixed {count} of {fixable.Count} profile(s).");
            if (count > 0)
            {
                retryDue = 0;
                host.Notify("Язык Chrome исправлен", "Сайты больше не видят в нём Россию. Интерфейс остался русским.", ToolTipIcon.Info);
            }
        }
        finally
        {
            working = false;
            // Whatever is left (Chrome opened in between, an error) is seen by this scan and tried again.
            await ScanAsync().ConfigureAwait(true);
            if (found.All(p => p.SignedIn))
            {
                requested = false;
                Render();
            }
        }
    }

    private void Render()
    {
        bool always = host.Settings.AlwaysFixLanguage;
        int signedIn = found.Count(p => p.SignedIn);
        var menu = LanguageMenu.For(found.Count - signedIn, signedIn, requested, always);
        Line.Visible = menu.Line is not null;
        Line.Text = menu.Line ?? string.Empty;
        Fix.Visible = menu.Fix;
        Cancel.Visible = menu.Cancel;
        Guide.Visible = menu.Guide;
        Always.Visible = menu.Always;
        Always.Checked = always;
        wait.Enabled = found.Count > signedIn && (requested || always);
    }

    /// <summary>A signed-in profile: sync brings an edited file back, only Chrome's own command works.</summary>
    private void ShowGuide()
    {
        var names = found.Where(p => p.SignedIn).Select(p => $"«{p.Name}»").ToList();
        var copyPage = new TaskDialogButton("Скопировать адрес") { AllowCloseDialog = false };
        var copyCommand = new TaskDialogButton("Скопировать команду") { AllowCloseDialog = false };
        copyPage.Click += (_, _) => Copy(ChromeLanguages.SettingsPage);
        copyCommand.Click += (_, _) => Copy(ChromeLanguages.RemoveCommand);
        var close = new TaskDialogButton("Готово");
        TaskDialog.ShowDialog(new TaskDialogPage
        {
            Caption = "Kill Switch for Happ",
            Heading = "Как убрать Россию из языка Chrome",
            Text = $"Откройте Chrome с профилем {string.Join(", ", names)}.\n\n" +
                "1. Нажмите «Скопировать адрес», вставьте его в адресную строку Chrome и нажмите Enter.\n" +
                "2. Нажмите F12. Откроется панель, в ней выберите вкладку Console (Консоль).\n" +
                "3. Нажмите «Скопировать команду», вставьте её внизу панели и нажмите Enter.\n\n" +
                "Если Chrome не даёт вставить, наберите allow pasting, нажмите Enter и вставьте ещё раз.\n\n" +
                "На один аккаунт Google достаточно одного раза. Интерфейс Chrome останется русским.",
            Icon = TaskDialogIcon.Information,
            Buttons = { copyPage, copyCommand, close },
            DefaultButton = close,
            AllowCancel = true,
        });
        host.Run(() => RefreshAsync(now: true));
    }

    private void Copy(string text)
    {
        try
        {
            Clipboard.SetText(text);
        }
        catch (System.Runtime.InteropServices.ExternalException e)
        {
            host.Log($"Clipboard is busy: {e.Message}");
        }
    }
}
