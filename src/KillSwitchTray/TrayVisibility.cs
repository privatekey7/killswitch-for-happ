using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace HappKillSwitch.Tray;

/// <summary>
/// Windows 11 puts a new tray icon in the hidden overflow. The icon is the whole point here, so the
/// first time it shows the tray promotes itself to the taskbar, as the user would in Settings. Explorer
/// creates the entry a moment after the icon appears; a value the user set (shown or hidden) is kept.
/// </summary>
internal static partial class TrayVisibility
{
    private const string Root = @"Control Panel\NotifyIconSettings";

    /// <returns>True when the entry was found (promoted now or left as the user set it).</returns>
    public static bool PromoteOnce()
    {
        string? self = Environment.ProcessPath;
        using var root = Registry.CurrentUser.OpenSubKey(Root);
        if (self is null || root is null)
        {
            return root is null;   // not Windows 11: nothing to do
        }

        foreach (var name in root.GetSubKeyNames())
        {
            using var entry = root.OpenSubKey(name, writable: true);
            if (entry?.GetValue("ExecutablePath") is string path && NotifyIconPath.Matches(path, self, KnownFolder))
            {
                if (entry.GetValue("IsPromoted") is null)
                {
                    entry.SetValue("IsPromoted", 1, RegistryValueKind.DWord);
                }

                return true;
            }
        }

        return false;
    }

    private static string? KnownFolder(Guid id)
    {
        if (SHGetKnownFolderPath(id, 0, IntPtr.Zero, out IntPtr p) != 0)
        {
            Marshal.FreeCoTaskMem(p);
            return null;
        }

        try
        {
            return Marshal.PtrToStringUni(p);
        }
        finally
        {
            Marshal.FreeCoTaskMem(p);
        }
    }

    [LibraryImport("shell32.dll")]
    private static partial int SHGetKnownFolderPath(in Guid id, uint flags, IntPtr token, out IntPtr path);
}
