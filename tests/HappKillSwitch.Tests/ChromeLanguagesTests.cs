using System.Text;

namespace HappKillSwitch.Tests;

public sealed class ChromeLanguagesTests : IDisposable
{
    private const string Dirty = """{"account_values":{"intl":{"selected_languages":"ru-RU,en"}},"a":[1,{"intl":{}}],"intl":{"selected_languages":"ru-RU,ru,en-US,en"},"n":12345678901234567890,"s":"\ud83d Чат"}""";

    private readonly string root = Directory.CreateTempSubdirectory("ks-chrome").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    [Theory]
    [InlineData("ru-RU,ru,en-US,en", "ru,en-US,en")]
    [InlineData("en-US,ru-RU,en", "en-US,ru,en")]
    [InlineData("ru,en-US", "ru,en-US")]
    [InlineData("tt-Cyrl-RU,en", "tt,en")]
    [InlineData("ru-RU", "ru")]
    public void The_country_goes_and_the_language_stays(string list, string expected) =>
        Assert.Equal(expected, ChromeLanguages.WithoutCountry(list));

    [Fact]
    public void Only_the_top_level_list_changes_and_every_other_byte_stays()
    {
        string cleaned = Encoding.UTF8.GetString(ChromeLanguages.Clean(Encoding.UTF8.GetBytes(Dirty))!);
        Assert.Equal(Dirty.Replace("ru-RU,ru,en-US,en", "ru,en-US,en", StringComparison.Ordinal), cleaned);
    }

    /// <summary>The laptop of 25 December 2026: ru-RU left in the profile, a clean list in the account, a false alarm.</summary>
    [Theory]
    [InlineData("ru,en-US", "ru-RU,ru", true, false)]
    [InlineData("ru-RU,ru", "ru,en-US", true, true)]
    [InlineData("ru,en-US", "ru-RU,ru", false, true)]
    [InlineData("ru-RU,ru", "ru,en-US", false, false)]
    public void The_account_list_wins_only_in_a_signed_in_profile(string account, string own, bool signedIn, bool sends)
    {
        string json = $$$"""{"account_values":{"intl":{"selected_languages":"{{{account}}}"},"x":{"y":1}},"intl":{"accept_languages":"ru-RU","selected_languages":"{{{own}}}"}}""";
        Assert.Equal(sends, ChromeLanguages.SendsCountry(Encoding.UTF8.GetBytes(json), signedIn));
    }

    [Fact]
    public void A_signed_in_profile_without_an_account_list_uses_its_own() =>
        Assert.True(ChromeLanguages.SendsCountry(Encoding.UTF8.GetBytes("""{"intl":{"selected_languages":"ru-RU"}}"""), signedIn: true));

    [Fact]
    public void Both_lists_are_cleaned()
    {
        byte[] json = Encoding.UTF8.GetBytes("""{"intl":{"accept_languages":"ru-RU,ru","selected_languages":"ru-RU,ru"},"z":1}""");
        Assert.Equal("""{"intl":{"accept_languages":"ru","selected_languages":"ru"},"z":1}""", Encoding.UTF8.GetString(ChromeLanguages.Clean(json)!));
    }

    [Theory]
    [InlineData("""{"intl":{"selected_languages":"ru,en"}}""")]
    [InlineData("""{"intl":5}""")]
    [InlineData("""{"other":{"selected_languages":"ru-RU"}}""")]
    [InlineData("""{"intl":{"selected_languages":"ru-RU""")]
    [InlineData("")]
    public void Nothing_to_do_or_unreadable_is_left_alone(string json) =>
        Assert.Null(ChromeLanguages.Clean(Encoding.UTF8.GetBytes(json)));

    [Fact]
    public void Finds_profiles_with_their_names_and_sign_in()
    {
        AddProfiles();
        var found = ChromeLanguages.FindNamingRussia(root);
        Assert.Equal([("Работа", false), ("Личный", true)], found.Select(p => (p.Name, p.SignedIn)));
    }

    [Fact]
    public void No_chrome_means_no_profiles() => Assert.Empty(ChromeLanguages.FindNamingRussia(Path.Combine(root, "none")));

    [Fact]
    public void Fix_keeps_a_backup_and_then_finds_nothing()
    {
        AddProfiles();
        var profile = ChromeLanguages.FindNamingRussia(root)[0];
        Assert.True(ChromeLanguages.Fix(root, profile));
        Assert.Equal(Dirty, File.ReadAllText(Path.Combine(profile.Dir, "Preferences" + ChromeLanguages.BackupSuffix)));
        Assert.DoesNotContain(ChromeLanguages.FindNamingRussia(root), p => p.Name == "Работа");
        Assert.False(ChromeLanguages.Fix(root, profile));
    }

    [Fact]
    public void A_running_chrome_and_a_signed_in_profile_are_not_touched()
    {
        AddProfiles();
        var found = ChromeLanguages.FindNamingRussia(root);
        Assert.False(ChromeLanguages.Fix(root, found[1]));
        File.WriteAllText(Path.Combine(root, "lockfile"), string.Empty);
        Assert.False(ChromeLanguages.Fix(root, found[0]));
        Assert.All(found, p => Assert.Equal(Dirty, File.ReadAllText(Path.Combine(p.Dir, "Preferences"))));
    }

    [Fact]
    public void Menu_is_silent_when_all_is_well()
    {
        Assert.Equal(new LanguageMenu(null, false, false, false, false), LanguageMenu.For(0, 0, false, false));
        Assert.Equal(new LanguageMenu(null, false, false, false, true), LanguageMenu.For(0, 0, false, true));
    }

    [Fact]
    public void Menu_offers_the_fix_then_waits_for_chrome()
    {
        Assert.Equal(new LanguageMenu("Chrome выдаёт сайтам Россию (ru-RU)", true, false, false, true), LanguageMenu.For(1, 0, false, false));
        Assert.Equal(new LanguageMenu("Закройте Chrome, и язык исправится", false, true, false, true), LanguageMenu.For(1, 0, true, false));
        Assert.Equal(new LanguageMenu("Закройте Chrome, и язык исправится", false, false, false, true), LanguageMenu.For(1, 0, false, true));
        Assert.Equal("Chrome работает в фоне: закройте его через значок у часов", LanguageMenu.For(1, 0, true, false, background: true).Line);
    }

    [Fact]
    public void Menu_explains_a_signed_in_profile() =>
        Assert.Equal(new LanguageMenu("Chrome выдаёт сайтам Россию (ru-RU)", false, false, true, false), LanguageMenu.For(0, 1, false, false));

    private void AddProfiles()
    {
        File.WriteAllText(Path.Combine(root, "Local State"),
            """{"profile":{"info_cache":{"Default":{"name":"Работа","gaia_id":""},"Profile 1":{"name":"Личный","gaia_id":"1"},"Profile 2":{"name":"Чистый"}}}}""");
        foreach (var (dir, json) in new[] { ("Default", Dirty), ("Profile 1", Dirty), ("Profile 2", "{}"), ("Profile 3", Dirty) })
        {
            Directory.CreateDirectory(Path.Combine(root, dir));
            File.WriteAllText(Path.Combine(root, dir, "Preferences"), json);
        }
    }
}
