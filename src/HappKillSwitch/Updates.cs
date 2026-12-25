using System.Security.Cryptography;

namespace HappKillSwitch;

/// <summary>
/// New versions from this project's GitHub releases. Plain release addresses, not the API: that one
/// allows 60 requests an hour per IP, and behind a VPN the IP is shared.
/// </summary>
public sealed class Updates : IDisposable
{
    private const string Releases = "https://github.com/privatekey7/killswitch-for-happ/releases";
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(20);

    public static readonly string DownloadDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"HappKillSwitch\update");

    /// <summary>
    /// Only a progress window: no questions, no restart. The boxes ticked at the first setup are kept,
    /// and Setup asks for UAC by itself, so the new tray starts with the user's normal rights.
    /// </summary>
    public static readonly IReadOnlyList<string> SetupArguments = ["/SILENT", "/SUPPRESSMSGBOXES", "/NORESTART"];

    private readonly HttpClient http;

    public Updates()
        : this(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(10) })
    {
    }

    /// <param name="handler">Must not follow redirects: the answer of "latest" is the redirect itself.</param>
    public Updates(HttpMessageHandler handler) => http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };

    public static string SetupName(Version version) => $"KillSwitchForHapp-Setup-{version}.exe";

    /// <summary>.../releases/tag/v1.2.3 -> 1.2.3; anything else, a pre-release included, is null.</summary>
    public static Version? VersionFromTag(Uri? location)
    {
        const string Prefix = Releases + "/tag/v";
        string text = location?.OriginalString ?? string.Empty;
        return text.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)
            && Version.TryParse(text[Prefix.Length..], out var v) && v is { Build: >= 0, Revision: -1 } ? v : null;
    }

    /// <summary>A build from source (0.0.0) is nobody's older version.</summary>
    public static bool IsNewer(Version latest, Version current)
    {
        ArgumentNullException.ThrowIfNull(latest);
        ArgumentNullException.ThrowIfNull(current);
        var installed = new Version(current.Major, current.Minor, Math.Max(current.Build, 0));
        return installed > new Version(0, 0, 0) && latest > installed;
    }

    /// <summary>The hash from "hash  file name"; null when the line is about another file.</summary>
    public static string? ParseSha256(string text, string fileName)
    {
        ArgumentNullException.ThrowIfNull(text);
        var parts = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 2 && parts[1].TrimStart('*') == fileName && parts[0].Length == 64 && parts[0].All(char.IsAsciiHexDigit)
            ? parts[0]
            : null;
    }

    /// <returns>The latest released version, or null when GitHub gave no clear answer.</returns>
    public async Task<Version?> LatestAsync()
    {
        using var timeout = new CancellationTokenSource(CheckTimeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, Releases + "/latest");
            using var response = await http.SendAsync(request, timeout.Token).ConfigureAwait(false);
            return VersionFromTag(response.Headers.Location);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>
    /// Downloads Setup and checks it against the hash published with it. The returned stream keeps the
    /// file open for reading only: until it is closed nobody can swap the file between the check and the start.
    /// </summary>
    /// <exception cref="InvalidDataException">The file is not the published one.</exception>
    public async Task<FileStream> DownloadAsync(Version version, string dir, IProgress<int>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(version);
        using var timeout = new CancellationTokenSource(DownloadTimeout);
        string name = SetupName(version);
        string url = $"{Releases}/download/v{version}/{name}";
        string expected;
        using (var response = await GetAsync(new Uri(url + ".sha256"), timeout.Token).ConfigureAwait(false))
        {
            expected = ParseSha256(await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false), name)
                ?? throw new InvalidDataException($"No SHA-256 for {name}.");
        }

        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, name);
        using (var response = await GetAsync(new Uri(url), timeout.Token).ConfigureAwait(false))
        {
            var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
            await using (file.ConfigureAwait(false))
            {
                await CopyAsync(response, file, progress, timeout.Token).ConfigureAwait(false);
            }
        }

        var setup = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            string actual = Convert.ToHexString(await SHA256.HashDataAsync(setup, timeout.Token).ConfigureAwait(false));
            return string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase)
                ? setup
                : throw new InvalidDataException($"{name}: SHA-256 {actual}, published {expected}.");
        }
        catch
        {
            await setup.DisposeAsync().ConfigureAwait(false);
            File.Delete(path);
            throw;
        }
    }

    /// <summary>Removes downloaded installers; one still running stays until the next time.</summary>
    public static void CleanUp(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // In use: the next start of the tray removes it.
        }
    }

    public void Dispose() => http.Dispose();

    private static async Task CopyAsync(HttpResponseMessage response, FileStream file, IProgress<int>? progress, CancellationToken cancel)
    {
        long total = response.Content.Headers.ContentLength ?? 0;
        long done = 0;
        int shown = -1;
        var buffer = new byte[81920];
        var body = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
        await using (body.ConfigureAwait(false))
        {
            int read;
            while ((read = await body.ReadAsync(buffer, cancel).ConfigureAwait(false)) > 0)
            {
                await file.WriteAsync(buffer.AsMemory(0, read), cancel).ConfigureAwait(false);
                done += read;
                int percent = total > 0 ? (int)(done * 100 / total) : 0;
                if (percent != shown)
                {
                    progress?.Report(shown = percent);
                }
            }
        }
    }

    /// <summary>GitHub sends a file from another host: follows a few redirects, HTTPS only.</summary>
    private async Task<HttpResponseMessage> GetAsync(Uri uri, CancellationToken cancel)
    {
        for (int hop = 0; hop < 5; hop++)
        {
            var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                return response;
            }

            var next = response.Headers.Location;
            var status = response.StatusCode;
            response.Dispose();
            if (next is null)
            {
                throw new HttpRequestException($"{uri.Host}: HTTP {(int)status}.");
            }

            uri = new Uri(uri, next);
            if (uri.Scheme != Uri.UriSchemeHttps)
            {
                throw new HttpRequestException($"{uri.Host}: redirect away from HTTPS.");
            }
        }

        throw new HttpRequestException("Too many redirects.");
    }
}
