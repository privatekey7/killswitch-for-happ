namespace HappKillSwitch.Tray;

/// <summary>What a part of the menu needs from the tray.</summary>
internal interface ITrayHost
{
    TraySettings Settings { get; }

    void Remember(TraySettings settings);

    void Notify(string title, string text, ToolTipIcon kind);

    void Log(string line);

    /// <summary>Runs a menu or timer action; an exception goes to the log instead of killing the tray.</summary>
    void Run(Func<Task> action);
}
