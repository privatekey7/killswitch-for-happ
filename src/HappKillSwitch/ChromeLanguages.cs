using System.Text.Json;

namespace HappKillSwitch;

/// <param name="Name">The name the user gave the profile in Chrome.</param>
/// <param name="SignedIn">Signed in to Google: sync brings an edited list back, only Chrome itself can change it.</param>
public sealed record ChromeProfile(string Dir, string Name, bool SignedIn);

/// <summary>
/// The language list Chrome sends to every site (Accept-Language, navigator.languages). A tag like
/// ru-RU names the country behind any VPN; plain "ru" names only a language. Chrome puts ru-RU into
/// every new profile with a Russian interface and shows no button to remove it.
/// </summary>
public static class ChromeLanguages
{
    public const string BlockedRegion = "RU";

    public const string SettingsPage = "chrome://settings/languages";

    /// <summary>What Chrome's own Remove button calls; for the console of <see cref="SettingsPage"/>.</summary>
    public const string RemoveCommand = "chrome.languageSettingsPrivate.disableLanguage('ru-RU')";

    public const string BackupSuffix = ".killswitch-backup";

    /// <summary>The user's Chrome. The Runet window lives in its own folder and keeps ru-RU: it is for Russian sites.</summary>
    public static readonly string DefaultRoot = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Google\Chrome\User Data");

    /// <summary>Chrome holds this file while it runs on the folder; Windows deletes it even after a crash.</summary>
    public static bool IsRunning(string root) => File.Exists(Path.Combine(root, "lockfile"));

    /// <summary>Profiles whose list names Russia. Unreadable ones are left out: the next scan sees them.</summary>
    public static IReadOnlyList<ChromeProfile> FindNamingRussia(string root) =>
        [.. Profiles(root).Where(p => ReadPreferences(p.Dir) is { } json && Clean(json) is not null)];

    /// <summary>
    /// Removes the country from one profile, keeping a copy of its settings next to them.
    /// Chrome must be closed: it writes its own copy of the settings on exit.
    /// </summary>
    /// <returns>False when there was nothing to change or Chrome is running.</returns>
    public static bool Fix(string root, ChromeProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        string path = PreferencesPath(profile.Dir);
        if (profile.SignedIn || IsRunning(root) || Clean(File.ReadAllBytes(path)) is not { } cleaned)
        {
            return false;
        }

        string temp = path + ".killswitch-new";
        File.WriteAllBytes(temp, cleaned);
        if (IsRunning(root))
        {
            File.Delete(temp);
            return false;
        }

        File.Replace(temp, path, path + BackupSuffix);
        return true;
    }

    /// <summary>ru-RU,ru,en -> ru,en; ru-RU,en -> ru,en: the language stays in its place, the country goes.</summary>
    public static string WithoutCountry(string list)
    {
        ArgumentNullException.ThrowIfNull(list);
        var tags = list.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(t => NamesRussia(t) ? t.Split('-', '_')[0] : t);
        return string.Join(',', tags.Distinct(StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The settings file with only the two language values replaced and every other byte as it was.
    /// Null when no list names Russia or the file is not readable JSON.
    /// </summary>
    public static byte[]? Clean(byte[] preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        List<(int Start, int End, string Value)> lists;
        try
        {
            lists = Locate(preferences);
        }
        catch (JsonException)
        {
            return null;
        }

        if (!lists.Exists(l => l.Value.Split(',').Any(NamesRussia)))
        {
            return null;
        }

        using var result = new MemoryStream(preferences.Length);
        int copied = 0;
        foreach (var (start, end, value) in lists)
        {
            result.Write(preferences, copied, start - copied);
            result.Write(JsonSerializer.SerializeToUtf8Bytes(WithoutCountry(value)));
            copied = end;
        }

        result.Write(preferences, copied, preferences.Length - copied);
        return result.ToArray();
    }

    private static bool NamesRussia(string tag) =>
        tag.Trim().Split('-', '_').Skip(1).Contains(BlockedRegion, StringComparer.OrdinalIgnoreCase);

    /// <summary>intl.selected_languages (the one Chrome follows) and intl.accept_languages, only at the top level.</summary>
    private static List<(int Start, int End, string Value)> Locate(byte[] json)
    {
        var found = new List<(int, int, string)>();
        var reader = new Utf8JsonReader(json);
        bool inIntl = false;
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                inIntl = false; // Every other object is skipped whole, so this closes intl or the file.
                continue;
            }

            if (reader.TokenType != JsonTokenType.PropertyName)
            {
                continue;
            }

            bool intl = !inIntl && reader.ValueTextEquals("intl");
            bool list = inIntl && (reader.ValueTextEquals("selected_languages") || reader.ValueTextEquals("accept_languages"));
            reader.Read();
            if (intl && reader.TokenType == JsonTokenType.StartObject)
            {
                inIntl = true;
            }
            else if (list && reader.TokenType == JsonTokenType.String)
            {
                found.Add(((int)reader.TokenStartIndex, (int)reader.BytesConsumed, reader.GetString()!));
            }
            else
            {
                reader.Skip();
            }
        }

        return found;
    }

    private static string PreferencesPath(string profileDir) => Path.Combine(profileDir, "Preferences");

    private static byte[]? ReadPreferences(string profileDir) => TryRead(PreferencesPath(profileDir));

    private static byte[]? TryRead(string path)
    {
        try
        {
            return File.ReadAllBytes(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Chrome's own list of profiles, from "Local State"; folders of deleted profiles are not in it.</summary>
    private static List<ChromeProfile> Profiles(string root)
    {
        var profiles = new List<ChromeProfile>();
        if (TryRead(Path.Combine(root, "Local State")) is not { } state)
        {
            return profiles;
        }

        try
        {
            using var doc = JsonDocument.Parse(state);
            if (!TryObject(doc.RootElement, "profile", out var profile) || !TryObject(profile, "info_cache", out var cache))
            {
                return profiles;
            }

            foreach (var entry in cache.EnumerateObject().Where(e => e.Value.ValueKind == JsonValueKind.Object))
            {
                string name = Text(entry.Value, "name") is { Length: > 0 } n ? n : entry.Name;
                bool signedIn = Text(entry.Value, "gaia_id").Length > 0;
                profiles.Add(new ChromeProfile(Path.Combine(root, entry.Name), name, signedIn));
            }
        }
        catch (JsonException)
        {
            // Half-written while Chrome runs: the next scan reads it whole.
        }

        return profiles;
    }

    private static bool TryObject(JsonElement parent, string name, out JsonElement value) =>
        parent.TryGetProperty(name, out value) && value.ValueKind == JsonValueKind.Object;

    private static string Text(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : string.Empty;
}

/// <summary>What the menu shows about Chrome's language. Null line: nothing to say.</summary>
public sealed record LanguageMenu(string? Line, bool Fix, bool Cancel, bool Guide, bool Always)
{
    /// <param name="fixable">Profiles the tray can fix itself.</param>
    /// <param name="signedIn">Profiles only Chrome can fix.</param>
    /// <param name="requested">The user clicked "fix" and Chrome is still open.</param>
    /// <param name="always">The user chose to fix without asking.</param>
    public static LanguageMenu For(int fixable, int signedIn, bool requested, bool always)
    {
        bool waiting = fixable > 0 && (requested || always);
        string? line = waiting ? "Закройте Chrome, и язык исправится"
            : fixable + signedIn > 0 ? "Chrome выдаёт сайтам Россию (ru-RU)"
            : null;
        return new LanguageMenu(
            line,
            Fix: fixable > 0 && !waiting,
            Cancel: waiting && !always,
            Guide: signedIn > 0,
            Always: always || fixable > 0);
    }
}
