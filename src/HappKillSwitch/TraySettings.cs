using System.Text.Json;

namespace HappKillSwitch;

/// <summary>What the tray remembers between starts. A lost or broken file means the defaults.</summary>
/// <param name="AlwaysFixLanguage">Fix Chrome's language without asking.</param>
/// <param name="LanguageNotified">The user was told about ru-RU; forgotten once no profile has it.</param>
/// <param name="UpdateNotified">The version the user was told about: one notification per version.</param>
/// <param name="LastVersion">The version that ran last: another one now means an update has finished.</param>
public sealed record TraySettings(
    bool AlwaysFixLanguage = false,
    bool LanguageNotified = false,
    string? UpdateNotified = null,
    string? LastVersion = null)
{
    public static TraySettings Load(string path)
    {
        try
        {
            return JsonSerializer.Deserialize<TraySettings>(File.ReadAllBytes(path)) ?? new TraySettings();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return new TraySettings();
        }
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + ".new";
        File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(this));
        File.Move(temp, path, overwrite: true);
    }
}
