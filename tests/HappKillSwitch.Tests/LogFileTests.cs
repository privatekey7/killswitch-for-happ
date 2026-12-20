namespace HappKillSwitch.Tests;

public sealed class LogFileTests : IDisposable
{
    private readonly string dir = Directory.CreateTempSubdirectory("ks-log-").FullName;

    private string LogPath => Path.Combine(dir, "killswitch.log");

    [Fact]
    public void Lines_are_appended_with_a_timestamp()
    {
        using (var w = LogFile.OpenAppend(LogPath))
        {
            w.WriteLine("first");
        }

        using (var w = LogFile.OpenAppend(LogPath))
        {
            w.WriteLine("second");
        }

        var lines = File.ReadAllLines(LogPath);
        Assert.Equal(2, lines.Length);
        Assert.Matches(@"^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d{3} first$", lines[0]);
        Assert.EndsWith(" second", lines[1], StringComparison.Ordinal);
    }

    [Fact]
    public void A_full_log_moves_to_dot_1_and_a_new_one_starts()
    {
        File.WriteAllText(LogPath, new string('x', 200));
        File.WriteAllText(LogPath + ".1", "older");

        using (var w = LogFile.OpenAppend(LogPath, maxBytes: 100))
        {
            w.WriteLine("fresh");
        }

        Assert.Equal(new string('x', 200), File.ReadAllText(LogPath + ".1"));
        Assert.EndsWith(" fresh", Assert.Single(File.ReadAllLines(LogPath)), StringComparison.Ordinal);
    }

    [Fact]
    public void State_line_counts_boot_time_and_disabled_filters()
    {
        InstalledFilter F(int i, FilterLifetime life, bool disabled = false) =>
            new(i, "f", IpVersion.V4, life, 1, FilterAction.Block, 0, disabled);

        Assert.Equal("off", KillSwitch.DescribeState(null));
        Assert.Equal("off", KillSwitch.DescribeState([]));
        Assert.Equal(
            "on, 3 filters: 2 persistent, 1 boot-time, 1 disabled",
            KillSwitch.DescribeState([F(0, FilterLifetime.Persistent), F(1, FilterLifetime.Persistent, true), F(10, FilterLifetime.BootTime)]));
    }

    public void Dispose() => Directory.Delete(dir, recursive: true);
}
