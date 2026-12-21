using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FufuLauncher.Helpers;
using FufuLauncher.Services.MiHoYo.Networking;
using FufuLauncher.ViewModels;
using Xunit;

namespace FufuLauncher.Tests;

public sealed class LocalizationTests
{
    private static readonly Regex PlaceholderRegex = new(@"\{[0-9]+(?:[^}]*)\}", RegexOptions.Compiled);

    private static string RepoRoot
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "FufuLauncher.sln")))
            {
                dir = dir.Parent;
            }
            return dir?.FullName ?? throw new DirectoryNotFoundException("Could not locate FufuLauncher.sln");
        }
    }

    [Theory]
    [InlineData(AppLanguage.vi, "vi-VN")]
    [InlineData(AppLanguage.enUS, "en-US")]
    [InlineData(AppLanguage.zhCN, "zh-CN")]
    public void ExplicitLanguageResolvesCorrectCulture(AppLanguage language, string expected)
    {
        Assert.Equal(expected, LanguagePreferenceResolver.Resolve(language, ["en-US"]));
    }

    [Theory]
    [InlineData("vi", "vi-VN")]
    [InlineData("vi-VN", "vi-VN")]
    [InlineData("en-GB", "en-US")]
    [InlineData("zh-Hans-CN", "zh-CN")]
    public void SystemLanguageResolvesToSupportedCulture(string systemPreference, string expected)
    {
        Assert.Equal(expected, LanguagePreferenceResolver.Resolve(AppLanguage.Default, [systemPreference]));
    }

    [Theory]
    [InlineData("vi-VN", "vi-vn", "vi-vn,en-US;q=0.8,en;q=0.7")]
    [InlineData("vi", "vi-vn", "vi-vn,en-US;q=0.8,en;q=0.7")]
    [InlineData("en-US", "zh-cn", "zh-CN,en-US;q=0.8")]
    [InlineData("zh-CN", "zh-cn", "zh-CN,en-US;q=0.8")]
    [InlineData("ja-JP", "zh-cn", "zh-CN,en-US;q=0.8")]
    [InlineData(null, "zh-cn", "zh-CN,en-US;q=0.8")]
    public void HoyolabLanguageHelperUsesVietnameseOnlyForVietnamese(string? culture, string expectedLang, string expectedAccept)
    {
        Assert.Equal(expectedLang, HoyolabLanguageHelper.GetLanguageCode(culture));
        Assert.Equal(expectedAccept, HoyolabLanguageHelper.GetAcceptLanguage(culture));
    }

    [Fact]
    public void OnlyVietnameseChangesAnnouncementFontAndResourceFallbacks()
    {
        foreach (var language in Enum.GetValues<AppLanguage>())
        {
            var culture = LanguagePreferenceResolver.Resolve(language, []);
            bool vi = language == AppLanguage.vi;
            Assert.Equal(vi ? "zh-cn-l.ttf" : "zh-cn.ttf", LanguagePreferenceResolver.AnnouncementFont(culture));
            Assert.Equal(vi ? ("en-US", "zh-CN") : ("zh-CN", "en-US"),
                LanguagePreferenceResolver.ResourceFallbacks(culture));
        }
    }

    [Fact]
    public void OnlyLocalizedHoyolabRequestsOptIntoVietnamese()
    {
        try
        {
            foreach (var language in Enum.GetValues<AppLanguage>())
            {
                ResourceExtensions.CurrentCulture = LanguagePreferenceResolver.Resolve(language, []);
                bool vi = language == AppLanguage.vi;
                using var request = new HttpRequestMessage();
                MiHoYoHeaderFactory.ApplyHoyolabWebHeaders(request, "", "device", includeDs: false,
                    language: HoyolabLanguageHelper.GetLanguageCode());
                Assert.Equal(vi ? "vi-vn" : "zh-cn", Assert.Single(request.Headers.GetValues("x-rpc-language")));
                Assert.Equal(vi ? "vi-vn,en-US;q=0.8,en;q=0.7" : "zh-CN,en-US;q=0.8",
                    HoyolabLanguageHelper.GetAcceptLanguage());

                using var unlocalized = new HttpRequestMessage();
                MiHoYoHeaderFactory.ApplyHoyolabWebHeaders(unlocalized, "", "device", includeDs: false);
                Assert.Equal("zh-cn", Assert.Single(unlocalized.Headers.GetValues("x-rpc-language")));
                Assert.False(unlocalized.Headers.Contains("Accept-Language"));
            }
        }
        finally
        {
            ResourceExtensions.CurrentCulture = null;
        }
    }

    [Fact]
    public void LauncherVietnameseReswMatchesEnUsKeysPlaceholdersAndNfc()
    {
        var en = LoadResw(Path.Combine(RepoRoot, "FufuLauncher", "Strings", "en-US", "Resources.resw"));
        var zh = LoadResw(Path.Combine(RepoRoot, "FufuLauncher", "Strings", "zh-CN", "Resources.resw"));
        var vi = LoadResw(Path.Combine(RepoRoot, "FufuLauncher", "Strings", "vi-VN", "Resources.resw"));

        Assert.Equal(en.Count, zh.Count);
        Assert.Equal(en.Count, vi.Count);

        foreach (var (key, enVal) in en)
        {
            Assert.True(vi.TryGetValue(key, out var viVal), $"Missing vi-VN key: {key}");
            Assert.True(viVal.IsNormalized(NormalizationForm.FormC), $"Non-NFC string in vi-VN key: {key}");

            var enPh = PlaceholderRegex.Matches(enVal).Select(m => m.Value).OrderBy(x => x, StringComparer.Ordinal).ToArray();
            var viPh = PlaceholderRegex.Matches(viVal).Select(m => m.Value).OrderBy(x => x, StringComparer.Ordinal).ToArray();
            Assert.Equal(enPh, viPh);
        }
    }

    [Fact]
    public void DiaryResourcesCoverEveryLauncherLanguageAndMatchTheAccountEntry()
    {
        var strings = Path.Combine(RepoRoot, "FufuLauncher", "Strings");
        var reference = LoadResw(Path.Combine(strings, "en-US", "Resources.resw"))
            .Where(item => item.Key.StartsWith("GenshinData_", StringComparison.Ordinal)).ToList();

        foreach (var language in Enum.GetValues<AppLanguage>())
        {
            if (language == AppLanguage.Default) continue;
            var culture = LanguagePreferenceResolver.Resolve(language, []);
            var path = Path.Combine(strings, culture, "Resources.resw");
            var resources = LoadResw(path);
            var title = resources["GenshinData_TravelJournal"];
            Assert.Equal(resources["Account_TravelJournal"], title);
            Assert.NotEqual(resources["Home_WidgetNotes"], title);
            Assert.Contains(title, resources["GenshinData_Title"]);
            Assert.Contains(title, resources["Account_OpeningGenshinData"], StringComparison.OrdinalIgnoreCase);
            Assert.Contains(resources["GenshinData_GetDetails"], resources["GenshinData_Incomplete"]);
            foreach (var (key, text) in reference)
            {
                Assert.True(resources.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value),
                    $"Missing {key} in {path}");
                Assert.Equal(PlaceholderRegex.Matches(text).Select(m => m.Value).Order(),
                    PlaceholderRegex.Matches(value).Select(m => m.Value).Order());
            }
        }
    }

    [Fact]
    public void UpdaterVietnameseReswMatchesEnUsAndZhCnKeysAndPlaceholders()
    {
        var en = LoadResw(Path.Combine(RepoRoot, "UpdateFufuLauncher", "Strings", "en-US", "Resources.resw"));
        var zh = LoadResw(Path.Combine(RepoRoot, "UpdateFufuLauncher", "Strings", "zh-CN", "Resources.resw"));
        var vi = LoadResw(Path.Combine(RepoRoot, "UpdateFufuLauncher", "Strings", "vi-VN", "Resources.resw"));

        Assert.Equal(en.Count, zh.Count);
        Assert.Equal(en.Count, vi.Count);

        foreach (var (key, enVal) in en)
        {
            Assert.True(vi.TryGetValue(key, out var viVal), $"Missing updater vi-VN key: {key}");
            Assert.True(viVal.IsNormalized(NormalizationForm.FormC), $"Non-NFC string in updater vi-VN key: {key}");

            var enPh = PlaceholderRegex.Matches(enVal).Select(m => m.Value).OrderBy(x => x, StringComparer.Ordinal).ToArray();
            var viPh = PlaceholderRegex.Matches(viVal).Select(m => m.Value).OrderBy(x => x, StringComparer.Ordinal).ToArray();
            Assert.Equal(enPh, viPh);
        }
    }

    [Fact]
    public void VietnameseAchievementsCoverEveryBundledCategoryAndStage()
    {
        var path = Path.Combine(RepoRoot, "FufuLauncher", "Assets", "achievements.json");
        using var catalog = JsonDocument.Parse(File.ReadAllText(path));
        ResourceExtensions.CurrentCulture = "vi-VN";
        try
        {
            foreach (var category in catalog.RootElement.EnumerateArray())
            {
                var source = category.GetProperty("title").GetString()!;
                var name = GameLocalizationOverlay.TranslateAchievementCategory(source);
                Assert.NotEqual(source, name);
                Assert.False(string.IsNullOrWhiteSpace(name));
                foreach (var item in category.GetProperty("achievements").EnumerateArray())
                {
                    int id = item.GetProperty("id").GetInt32();
                    var localized = GameLocalizationOverlay.GetAchievementText(id);
                    Assert.True(localized != null, $"Missing Vietnamese achievement {id} in {source}");
                    Assert.False(string.IsNullOrWhiteSpace(localized.Title), $"Missing title for {id}");
                    Assert.False(string.IsNullOrWhiteSpace(localized.Description), $"Missing description for {id}");
                    Assert.DoesNotContain("{param", localized.Description);
                    Assert.True(localized.Title.IsNormalized() && localized.Description.IsNormalized(), $"Non-NFC text for {id}");
                }
            }

            Assert.Contains("45 ", GameLocalizationOverlay.GetAchievementText(80490)!.Description);
            Assert.Contains("90 ", GameLocalizationOverlay.GetAchievementText(80491)!.Description);
            Assert.Contains("180 ", GameLocalizationOverlay.GetAchievementText(80492)!.Description);
        }
        finally
        {
            ResourceExtensions.CurrentCulture = null;
        }
    }

    [Fact]
    public void VietnameseGameEntitiesExistAndAreValidJson()
    {
        string entPath = Path.Combine(RepoRoot, "FufuLauncher", "Assets", "Localization", "game-entities.vi-VN.json");
        using var entDoc = JsonDocument.Parse(File.ReadAllText(entPath));
        Assert.True(entDoc.RootElement.GetProperty("byId").EnumerateObject().Count() >= 300);
        Assert.True(entDoc.RootElement.GetProperty("byCnName").EnumerateObject().Count() >= 300);
    }

    private static Dictionary<string, string> LoadResw(string path)
    {
        var doc = XDocument.Load(path);
        var dict = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var el in doc.Root!.Elements("data"))
        {
            string? key = el.Attribute("name")?.Value;
            if (string.IsNullOrEmpty(key)) continue;
            string value = string.Join("\n", el.Elements("value").Select(v => v.Value));
            dict[key] = value;
        }
        return dict;
    }
}
