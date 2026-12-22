using System.Diagnostics;
using Microsoft.Win32;

namespace HappKillSwitch.Tray;

/// <summary>Opens the Runet window in Chrome or Edge, whichever is installed.</summary>
internal static class RunetLauncher
{
    private const string AppPaths = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\";

    public const string NoBrowser = "Нужен Chrome или Edge: ни один из них не найден.";

    /// <returns>False when there is neither Chrome nor Edge.</returns>
    public static bool Open()
    {
        var found = new[] { ("chrome", "chrome.exe"), ("edge", "msedge.exe") }
            .Select(b => (Id: b.Item1, Exe: Find(b.Item2)))
            .Where(b => b.Exe is not null)
            .Select(b => new Browser(b.Id, b.Exe!))
            .ToList();
        var browser = RunetWindow.Choose(found, id => Directory.Exists(Path.Combine(RunetWindow.ProfilesDir, id)));
        if (browser is null)
        {
            return false;
        }

        string profile = Path.Combine(RunetWindow.ProfilesDir, browser.Id);
        Directory.CreateDirectory(profile);
        var psi = new ProcessStartInfo(browser.Exe) { UseShellExecute = false };
        foreach (string a in RunetWindow.Arguments(profile, Installed.RunetProxyPort))
        {
            psi.ArgumentList.Add(a);
        }

        using var _ = Process.Start(psi);
        return true;
    }

    private static string? Find(string exe)
    {
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            using var key = hive.OpenSubKey(AppPaths + exe);
            if (key?.GetValue(null) is string path && File.Exists(path.Trim('"')))
            {
                return path.Trim('"');
            }
        }

        return null;
    }
}
