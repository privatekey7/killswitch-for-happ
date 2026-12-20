using System.ComponentModel;
using System.Diagnostics;

namespace HappKillSwitch.Tray;

internal enum DisableResult { Paused, Cancelled, Failed }

/// <summary>What the menu runs: the SYSTEM task, ks.exe through UAC, the leak report.</summary>
internal static class KsCommands
{
    private const int ErrorCancelled = 1223;   // the user said No in the UAC prompt

    private static readonly string System32 = Environment.GetFolderPath(Environment.SpecialFolder.System);

    /// <summary>
    /// Starts the SYSTEM task that runs 'ks.exe enable --boot'. Users may run it but not change it,
    /// so turning protection on needs no UAC and no admin.
    /// </summary>
    /// <returns>schtasks exit code: 0 the task was started.</returns>
    public static async Task<int> StartEnableTaskAsync()
    {
        var psi = new ProcessStartInfo(Path.Combine(System32, "schtasks.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in new[] { "/run", "/tn", Installed.TaskName })
        {
            psi.ArgumentList.Add(a);
        }

        using var p = Process.Start(psi) ?? throw new InvalidOperationException("schtasks did not start.");
        // Read both pipes, or a full one blocks schtasks; its text is in the OEM code page, not needed.
        var drain = Task.WhenAll(p.StandardOutput.ReadToEndAsync(), p.StandardError.ReadToEndAsync());
        await p.WaitForExitAsync().ConfigureAwait(true);
        await drain.ConfigureAwait(true);
        return p.ExitCode;
    }

    /// <summary>'ks.exe disable' from the admin-only folder, elevated through UAC: a pause until reboot.</summary>
    public static async Task<(DisableResult Result, int ExitCode)> DisableAsync()
    {
        var psi = new ProcessStartInfo(Installed.KsExe, "disable")
        {
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        try
        {
            using var p = Process.Start(psi);
            if (p is null)
            {
                return (DisableResult.Failed, -1);
            }

            await p.WaitForExitAsync().ConfigureAwait(true);
            return (p.ExitCode == 0 ? DisableResult.Paused : DisableResult.Failed, p.ExitCode);
        }
        catch (Win32Exception e) when (e.NativeErrorCode == ErrorCancelled)
        {
            return (DisableResult.Cancelled, ErrorCancelled);
        }
    }

    /// <summary>check-exit.ps1 in its own window: exit IP, DNS, WebRTC, IPv6 and the direct path.</summary>
    public static void OpenLeakReport()
    {
        // A fixed path from Program Files, quoted for its spaces; nothing user-supplied goes in.
        var psi = new ProcessStartInfo(Path.Combine(System32, @"WindowsPowerShell\v1.0\powershell.exe"),
            $"-NoProfile -NoExit -ExecutionPolicy Bypass -File \"{Installed.CheckExitScript}\"")
        {
            UseShellExecute = true,
            WorkingDirectory = Installed.Dir,
        };
        using var _ = Process.Start(psi);
    }

    public static void Open(string path)
    {
        using var _ = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }
}
