using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace HappKillSwitch.Tests;

public sealed class UpdatesTests : IDisposable
{
    private const string Repo = "https://github.com/privatekey7/killswitch-for-happ/releases";
    private static readonly Version V = new(1, 2, 3);
    private static readonly byte[] Setup = Encoding.ASCII.GetBytes("installer");

    private readonly string dir = Path.Combine(Path.GetTempPath(), "ks-update-" + Guid.NewGuid().ToString("N"));

    public void Dispose() => Updates.CleanUp(dir);

    [Theory]
    [InlineData(Repo + "/tag/v0.3.1", "0.3.1")]
    [InlineData(Repo + "/tag/v0.4.0-beta.1", null)]
    [InlineData(Repo + "/tag/v1.2", null)]
    [InlineData(Repo, null)]
    [InlineData("https://example.com/tag/v9.9.9", null)]
    public void Version_comes_only_from_our_release_tag(string location, string? expected) =>
        Assert.Equal(expected, Updates.VersionFromTag(new Uri(location))?.ToString());

    [Theory]
    [InlineData("0.4.0", "0.3.1.0", true)]
    [InlineData("0.4.0", "0.4.0.0", false)]
    [InlineData("0.3.1", "0.4.0.0", false)]
    [InlineData("0.10.0", "0.9.0.0", true)]
    [InlineData("0.4.0", "0.0.0.0", false)]   // a build from source
    public void Only_a_higher_version_is_newer(string latest, string current, bool expected) =>
        Assert.Equal(expected, Updates.IsNewer(Version.Parse(latest), Version.Parse(current)));

    [Fact]
    public void Hash_must_belong_to_the_file()
    {
        string hash = new('a', 64);
        Assert.Equal(hash, Updates.ParseSha256($"{hash}  a.exe", "a.exe"));
        Assert.Null(Updates.ParseSha256($"{hash}  b.exe", "a.exe"));
        Assert.Null(Updates.ParseSha256("Not Found", "a.exe"));
    }

    [Fact]
    public async Task Latest_is_read_from_the_redirect()
    {
        using var updates = new Updates(new FakeGitHub(Setup, Setup));
        Assert.Equal(V, await updates.LatestAsync());
    }

    [Fact]
    public async Task A_good_download_is_held_against_changes()
    {
        using var updates = new Updates(new FakeGitHub(Setup, Setup));
        await using var file = await updates.DownloadAsync(V, dir);
        Assert.Equal(Setup.Length, file.Length);
        Assert.Throws<IOException>(() => File.WriteAllText(file.Name, "swapped"));
        Assert.Throws<IOException>(() => File.Delete(file.Name));
    }

    [Fact]
    public async Task A_swapped_download_is_refused_and_removed()
    {
        using var updates = new Updates(new FakeGitHub(Encoding.ASCII.GetBytes("swapped!!"), Setup));
        await Assert.ThrowsAsync<InvalidDataException>(() => updates.DownloadAsync(V, dir));
        Assert.Empty(Directory.GetFiles(dir));
    }

    [Fact]
    public async Task A_redirect_away_from_https_is_refused()
    {
        using var updates = new Updates(new FakeGitHub(Setup, Setup, "http://files.example/"));
        await Assert.ThrowsAsync<HttpRequestException>(() => updates.DownloadAsync(V, dir));
    }

    [Fact]
    public void Settings_survive_a_restart_and_a_broken_file()
    {
        string path = Path.Combine(dir, "tray.json");
        Assert.Equal(new TraySettings(), TraySettings.Load(path));
        var settings = new TraySettings(true, true, "1.2.3", "1.2.2");
        settings.Save(path);
        Assert.Equal(settings, TraySettings.Load(path));
        File.WriteAllText(path, "{broken");
        Assert.Equal(new TraySettings(), TraySettings.Load(path));
    }

    /// <summary>GitHub as it answers: "latest" and every file are redirects.</summary>
    private sealed class FakeGitHub(byte[] served, byte[] published, string files = "https://files.example/") : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string url = request.RequestUri!.ToString();
            string name = Updates.SetupName(V);
            var response = new HttpResponseMessage(HttpStatusCode.OK);
            if (url == Repo + "/latest")
            {
                Redirect(response, Repo + "/tag/v1.2.3");
            }
            else if (url.StartsWith($"{Repo}/download/v1.2.3/", StringComparison.Ordinal))
            {
                Redirect(response, files + url[(url.LastIndexOf('/') + 1)..]);
            }
            else if (url == files + name + ".sha256")
            {
                response.Content = new StringContent($"{Convert.ToHexStringLower(SHA256.HashData(published))}  {name}");
            }
            else if (url == files + name)
            {
                response.Content = new ByteArrayContent(served);
            }
            else
            {
                response.StatusCode = HttpStatusCode.NotFound;
            }

            return Task.FromResult(response);
        }

        private static void Redirect(HttpResponseMessage response, string to)
        {
            response.StatusCode = HttpStatusCode.Found;
            response.Headers.Location = new Uri(to);
        }
    }
}
