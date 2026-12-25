using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;

namespace HappKillSwitch.Tray;

/// <summary>
/// The menu line about a new version: looks for one once a day, downloads and starts Setup on a click.
/// Setup replaces the files over the working filters, so the protection stays on.
/// </summary>
internal sealed class UpdateItem : IDisposable
{
    private static readonly TimeSpan CheckPeriod = TimeSpan.FromHours(24);
    private static readonly TimeSpan RetryPeriod = TimeSpan.FromHours(1);
    private static readonly Version Current = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);

    private readonly ITrayHost host;
    private readonly Updates updates = new();
    private Version? available;
    private long checkDue;
    private bool busy;

    public UpdateItem(ITrayHost host, Image shield)
    {
        this.host = host;
        Item = new ToolStripMenuItem { Image = shield, Visible = false };
        Item.Click += (_, _) => host.Run(InstallAsync);
        Updates.CleanUp(Updates.DownloadDir);
    }

    public ToolStripMenuItem Item { get; }

    public void Dispose() => updates.Dispose();

    /// <summary>The first start of another version: the update went through.</summary>
    public void GreetNewVersion()
    {
        string now = Current.ToString(3);
        string? before = host.Settings.LastVersion;
        if (before == now)
        {
            return;
        }

        host.Remember(host.Settings with { LastVersion = now });
        if (before is not null)
        {
            host.Notify("Kill Switch обновлён", $"Теперь у вас версия {now}.", ToolTipIcon.Info);
        }
    }

    /// <summary>Called on every refresh with a working tunnel; asks GitHub once a day.</summary>
    public async Task RefreshAsync()
    {
        if (busy || Environment.TickCount64 < checkDue)
        {
            return;
        }

        checkDue = Environment.TickCount64 + (long)RetryPeriod.TotalMilliseconds;
        if (await updates.LatestAsync().ConfigureAwait(true) is not { } latest)
        {
            return;
        }

        checkDue = Environment.TickCount64 + (long)CheckPeriod.TotalMilliseconds;
        available = Updates.IsNewer(latest, Current) ? latest : null;
        Render();
        if (available is not null && host.Settings.UpdateNotified != latest.ToString())
        {
            host.Log($"Update: {latest} is available, {Current.ToString(3)} is installed.");
            host.Remember(host.Settings with { UpdateNotified = latest.ToString() });
            host.Notify($"Вышла версия {latest}", "Обновить можно в меню значка, скачивать ничего не нужно.", ToolTipIcon.Info);
        }
    }

    private async Task InstallAsync()
    {
        if (busy || available is not { } version)
        {
            return;
        }

        busy = true;
        Item.Enabled = false;
        Item.Text = "Скачиваю обновление…";
        try
        {
            var progress = new Progress<int>(p => Item.Text = busy ? $"Скачиваю обновление… {p}%" : Item.Text);
            // Held open until Setup exits: nobody can swap the file that is about to get administrator rights.
            var setup = await updates.DownloadAsync(version, Updates.DownloadDir, progress).ConfigureAwait(true);
            await using (setup.ConfigureAwait(true))
            {
                Item.Text = "Устанавливаю обновление…";
                host.Log($"Update: {version} downloaded and verified, starting Setup.");
                int code = await RunSetupAsync(setup.Name).ConfigureAwait(true);

                // Setup closes this tray before it copies anything: still being here means it did not get that far.
                host.Log($"Update: Setup exit {code}.");
                host.Notify("Обновление не установлено", "Осталась прежняя версия, защита работает. Попробовать снова можно в меню значка.", ToolTipIcon.Warning);
            }
        }
        catch (Exception e) when (e is HttpRequestException or IOException or InvalidDataException or OperationCanceledException or UnauthorizedAccessException or Win32Exception)
        {
            host.Log($"Update failed: {e.Message}");
            host.Notify("Обновление не скачалось", "Осталась прежняя версия, защита работает. Попробуйте позже.", ToolTipIcon.Warning);
        }
        finally
        {
            busy = false;
            Render();
        }
    }

    private static async Task<int> RunSetupAsync(string path)
    {
        var psi = new ProcessStartInfo(path) { UseShellExecute = true };
        foreach (string a in Updates.SetupArguments)
        {
            psi.ArgumentList.Add(a);
        }

        using var p = Process.Start(psi);
        if (p is null)
        {
            return -1;
        }

        await p.WaitForExitAsync().ConfigureAwait(true);
        return p.ExitCode;
    }

    private void Render()
    {
        Item.Enabled = !busy;
        Item.Visible = available is not null;
        Item.Text = $"Обновить до {available}";
    }
}
