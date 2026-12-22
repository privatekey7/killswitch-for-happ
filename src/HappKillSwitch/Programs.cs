using Microsoft.Win32;

namespace HappKillSwitch;

/// <summary>Programs allowed past the tunnel: Happ and the Runet window proxy.</summary>
public static class Programs
{
    public const string DefaultHappDir = @"C:\Program Files\FlyFrogLLC\Happ";

    /// <summary>Happ's xray under our name, in an admin-only folder; only when the Runet window is installed.</summary>
    public static readonly string RunetProxy =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"HappKillSwitch\runet\xray-runet.exe");

    private static readonly string[] Skip = ["unins000.exe", "vc_redist.x64.exe"];

    /// <summary>
    /// Happ folder from the HappService entry. Read fresh on every
    /// enable, so a Happ update with new programs does not lock Happ out.
    /// </summary>
    public static string HappDir()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\HappService");
        if (key?.GetValue("ImagePath") is string image && image.Length > 0)
        {
            string exe = image.Trim();
            exe = exe.StartsWith('"') ? exe[1..exe.IndexOf('"', 1)] : exe.Split(' ')[0];
            string? dir = Path.GetDirectoryName(exe);
            if (!string.IsNullOrEmpty(dir))
            {
                return dir;
            }
        }

        return DefaultHappDir;
    }

    public static IReadOnlyList<string> Permitted(string? happDir = null)
    {
        string dir = happDir ?? HappDir();
        if (!Directory.Exists(dir))
        {
            throw new DirectoryNotFoundException($"Happ not found in '{dir}'.");
        }

        var apps = Directory.EnumerateFiles(dir, "*.exe", SearchOption.AllDirectories)
            .Where(f => !Skip.Contains(Path.GetFileName(f), StringComparer.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (File.Exists(RunetProxy))
        {
            apps.Add(RunetProxy);
        }

        return apps;
    }
}
