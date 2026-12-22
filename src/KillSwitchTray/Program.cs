namespace HappKillSwitch.Tray;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args is [RunetWindow.Argument])
        {
            ApplicationConfiguration.Initialize();
            if (!RunetLauncher.Open())
            {
                MessageBox.Show(RunetLauncher.NoBrowser, "Окно в Рунет", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }

            return;
        }

        // One tray per user session: the Run key and a manual start must not give two icons.
        using var single = new Mutex(true, @"Local\HappKillSwitch-Tray", out bool first);
        if (!first)
        {
            return;
        }

        ApplicationConfiguration.Initialize();
        using var app = new TrayApp();
        Application.Run(app);
    }
}
