using System.Text.Json;

namespace HappKillSwitch;

/// <param name="Name">The name the user gave the profile in Chrome.</param>
/// <param name="SignedIn">Signed in to Google: sync brings an edited list back, only Chrome itself can change it.</param>
public sealed record ChromeProfile(string Dir, string Name, bool SignedIn);

/// <summary>
/// The language list Chrome sends to every site (Accept-Language, navigator.languages). A tag like
/// ru-RU names the country behind any VPN; plain "ru" names only a language. Chrome puts ru-RU into
/// every new profile with a Russian interface and shows no button to remove it.
/// A signed-in profile has two lists, its own and the account's, and the account's one wins whole
/// (Chromium: common_syncable_prefs_database.cc, MergeBehavior::kNone). So an old ru-RU in the
/// profile's own list is harmless there, and editing that list changes nothing.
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
        [.. Profiles(root).Where(p => ReadPreferences(p.Dir) is { } json && SendsCountry(json, p.SignedIn))];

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

    /// <summary>Whether the list in force names Russia; false for unreadable settings.</summary>
    public static bool SendsCountry(byte[] preferences, bool signedIn)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        try
        {
            var lists = Locate(preferences);
            var account = lists.FindAll(l => l.Account);
            var inForce = signedIn && account.Count > 0 ? account : lists.FindAll(l => !l.Account);
            // Chrome rewrites accept_languages from selected_languages at every start.
            var leading = inForce.Find(l => l.Selected) ?? inForce.FirstOrDefault();
            return leading is not null && leading.Value.Split(',').Any(NamesRussia);
        }
        catch (JsonException)
        {
            return false;
        }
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
        List<LanguageList> lists;
        try
        {
            lists = Locate(preferences).FindAll(l => !l.Account);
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
        foreach (var (start, end, value, _, _) in lists)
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

    /// <summary>intl.selected_languages and intl.accept_languages: the profile's own and those under account_values.</summary>
    private static List<LanguageList> Locate(byte[] json)
    {
        var found = new List<LanguageList>();
        var path = new Stack<string>();
        var reader = new Utf8JsonReader(json);
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                path.TryPop(out _); // Every object off the path is skipped whole; the last one is the file itself.
                continue;
            }

            if (reader.TokenType != JsonTokenType.PropertyName)
            {
                continue;
            }

            string name = reader.GetString()!;
            reader.Read();
            bool inIntl = path.TryPeek(out string? parent) && parent == "intl";
            bool onPath = (name == "account_values" && path.Count == 0) || (name == "intl" && !inIntl);
            if (onPath && reader.TokenType == JsonTokenType.StartObject)
            {
                path.Push(name);
            }
            else if (inIntl && name is ("selected_languages" or "accept_languages") && reader.TokenType == JsonTokenType.String)
            {
                found.Add(new LanguageList((int)reader.TokenStartIndex, (int)reader.BytesConsumed, reader.GetString()!,
                    Selected: name == "selected_languages", Account: path.Count > 1));
            }
            else
            {
                reader.Skip();
            }
        }

        return found;
    }

    private sealed record LanguageList(int Start, int End, string Value, bool Selected, bool Account);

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
    /// <param name="background">Chrome has no window left and still runs.</param>
    public static LanguageMenu For(int fixable, int signedIn, bool requested, bool always, bool background = false)
    {
        bool waiting = fixable > 0 && (requested || always);
        string? line = waiting && background ? "Chrome работает в фоне: закройте его через значок у часов"
            : waiting ? "Закройте Chrome, и язык исправится"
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
